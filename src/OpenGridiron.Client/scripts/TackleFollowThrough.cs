// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal enum TackleImpactKind { FormWrap, ChaseDive, SideAngle, SoloFall }

/// <summary>Where a tackle is in its physical story. The stages overlap; physics gains influence region by region.</summary>
internal enum TackleStage { Approach, Engaged, Takedown, Ground }

/// <summary>A physically relevant moment: something hit something at a real place and speed.</summary>
internal readonly record struct TackleImpact(TackleImpactPart Part, Vector3 Point, Vector3 Velocity, float Speed,
    bool Carrier);

internal enum TackleImpactPart { Pads, Knee, Hip, Shoulder, Hand, Slide }

/// <summary>
/// Presentation-only interaction between a ball carrier and the defenders tackling him, from the last stride before
/// contact until both bodies settle on the turf. Each body is an 18-landmark articulated figure solved at 240 Hz that
/// follows its authored clip through muscles. Contact exchanges real momentum, hands take compliant, breakable grips,
/// and on the way down the clip lets go of the pelvis, torso, legs and arms one region at a time, so animation turns
/// into physics without a switch. Never mutates authoritative state or actor roots.
/// </summary>
/// <remarks>
/// While the simulation still runs, the bodies ride their committed roots and only a bounded visual offset closes the
/// tackler onto the runner. Once a down is committed the play is dead, and the same bodies carry their momentum through
/// contact, the fight for balance and the fall.
/// </remarks>
internal sealed class TackleFollowThrough
{
    /// <summary>One hand on the way to, or on, the carrier.</summary>
    internal readonly record struct HandReadout(Vector3 Wrist, Vector3 Goal, float Aim, bool Held);

    /// <summary>One body as the solver holds it now, copied out for the lab's overlays and the checks.</summary>
    internal readonly record struct BodyReadout(ContactActor Actor, TacklePlan Plan, AssistRole? Assist, bool Touched,
        Vector3 Center, Vector3 Velocity, Vector3 ContactSpot, HandReadout Left, HandReadout Right, Vector3? FootL,
        Vector3? FootR, float LegHold, float TrunkHold, float ArmHold, float Tone);

    private const float Substep = 1f / 240f;
    private const int ConstraintIterations = 6;
    private const float Gravity = 9.81f;
    private const float WorkRound = 2.4f;
    private const float MaximumHop = 0.35f;

    private const int Pelvis = 0;
    private const int HipL = 1;
    private const int HipR = 2;
    private const int Chest = 3;
    private const int ShoulderL = 4;
    private const int ShoulderR = 5;
    private const int Head = 6;
    private const int KneeL = 7;
    private const int KneeR = 8;
    private const int AnkleL = 9;
    private const int AnkleR = 10;
    private const int ToeL = 11;
    private const int ToeR = 12;
    private const int ElbowL = 13;
    private const int ElbowR = 14;
    private const int WristL = 15;
    private const int WristR = 16;
    private const int Spine = 17;
    private const int Count = TackleBodyPose.LandmarkCount;

    // Body regions that hand over to physics at their own pace.
    private const int PelvisRegion = 0;
    private const int TorsoRegion = 1;
    private const int HeadRegion = 2;
    private const int LegRegion = 3;
    private const int ArmRegion = 4;
    private const int Regions = 5;

    private static readonly int[] RegionOf =
    [
        PelvisRegion, PelvisRegion, PelvisRegion, TorsoRegion, TorsoRegion, TorsoRegion, HeadRegion,
        LegRegion, LegRegion, LegRegion, LegRegion, LegRegion, LegRegion,
        ArmRegion, ArmRegion, ArmRegion, ArmRegion, TorsoRegion
    ];

    // Segment masses in kilograms for a 98 kg athlete.
    private static readonly float[] BaseMass =
    [
        15f, 6f, 6f, 11f, 7f, 7f, 6.5f, 6.5f, 6.5f, 4.2f, 4.2f, 1.4f, 1.4f, 2.8f, 2.8f, 1.9f, 1.9f, 14f
    ];

    private static readonly float[] LandmarkRadii =
    [
        0.150f, 0.125f, 0.125f, 0.150f, 0.135f, 0.135f, 0.145f, 0.075f, 0.075f, 0.085f, 0.085f, 0.050f, 0.050f,
        0.060f, 0.060f, 0.050f, 0.050f, 0.150f
    ];

    // Capsules (start, end, radius in meters). The first six are the trunk, helmet and thighs; the arms collide only
    // with those, so wrapping arms close around a body instead of tangling with other arms.
    private static readonly (int A, int B, float Radius)[] Capsules =
    [
        (Pelvis, Spine, 0.165f), (Spine, Chest, 0.170f), (ShoulderL, ShoulderR, 0.135f), (Chest, Head, 0.138f),
        (HipL, KneeL, 0.098f), (HipR, KneeR, 0.098f), (HipL, HipR, 0.135f),
        (KneeL, AnkleL, 0.070f), (KneeR, AnkleR, 0.070f),
        (ShoulderL, ElbowL, 0.062f), (ShoulderR, ElbowR, 0.062f), (ElbowL, WristL, 0.048f), (ElbowR, WristR, 0.048f)
    ];

    private const int TrunkCapsules = 4;
    private const int FirstArmCapsule = 9;

    private readonly TackleTuning _tuning;
    private readonly Action<TackleImpact>? _onImpact;
    private readonly List<Body> _bodies = new(4);
    private readonly List<ContactActor> _risen = new(4);
    private readonly Body _runner;
    private readonly Body? _primary;
    private TackleFacts _facts;
    private readonly bool _leftTuck;
    private bool _live;
    private bool _downCommitted;
    private float _accumulator;
    private float _age;
    private float _fallAge;
    private float _quietSeconds;
    private bool _settled;
    private float _carrierBalance = 1f;
    private Vector3 _common;
    private Vector3 _topple;
    private readonly Vector3[] _dv = new Vector3[Count];

    /// <summary>A down that commits on the attempt tick, or with nobody on the carrier. The play is already over.</summary>
    public TackleFollowThrough(ContactActor? defender, ContactActor runner, PlayerSnapshot? hitDefender,
        PlayerSnapshot hitRunner, PlayerSnapshot? incomingDefender, PlayerSnapshot incomingRunner,
        IReadOnlyList<(ContactActor Actor, PlayerSnapshot Hit, PlayerSnapshot Incoming)>? extraTacklers = null,
        Action<TackleImpact>? onImpact = null, TackleTuning? tuning = null, ulong seed = 1)
        : this(runner, defender, FactsFor(runner, incomingRunner, defender, incomingDefender ?? hitDefender, seed), null,
            live: false, onImpact, tuning)
    {
        for (int i = 0; extraTacklers is not null && i < extraTacklers.Count; i++)
        {
            (ContactActor actor, _, PlayerSnapshot incoming) = extraTacklers[i];
            Join(actor, FactsFor(runner, incomingRunner, actor, incoming, seed + (ulong)i + 1));
        }

        TakeDown();
    }

    /// <param name="live">The simulation is still running this contact; the bodies ride their committed roots.</param>
    public TackleFollowThrough(ContactActor runner, ContactActor? defender, TackleFacts facts, TacklePlan? plan, bool live,
        Action<TackleImpact>? onImpact = null, TackleTuning? tuning = null)
    {
        Runner = runner;
        Defender = defender;
        _facts = facts;
        _live = live;
        _tuning = tuning ?? TackleTuning.Default;
        _onImpact = onImpact;
        _leftTuck = runner.BallInLeftArm;
        _runner = new Body(runner, facts.Carrier, target: null);
        _bodies.Add(_runner);
        _common = _runner.RootVelocity;
        if (defender is not null)
        {
            Plan = plan ?? TackleSelection.Plan(facts);
            _primary = new Body(defender, facts.Tackler, _runner) { Plan = Plan };
            _bodies.Add(_primary);
            StartStrike(_primary);
            float bearing = MathF.Abs(facts.Bearing);
            ImpactKind = bearing < 1.21f ? TackleImpactKind.FormWrap
                : bearing > 1.93f ? TackleImpactKind.ChaseDive : TackleImpactKind.SideAngle;
        }
        else
        {
            ImpactKind = TackleImpactKind.SoloFall;
        }

        runner.BeginTackleContact(_leftTuck);
        defender?.BeginTackleContact(leftTuck: false);
        Push();
    }

    public ContactActor? Defender { get; }
    public ContactActor Runner { get; }
    public TacklePlan Plan { get; }
    public TackleFacts Facts => _facts;
    public TackleImpactKind ImpactKind { get; }
    public TackleStage Stage { get; private set; }
    public TackleFinish? Finish { get; private set; }
    public bool Live => _live;
    public bool Settled => _settled;
    public float AgeSeconds => _age;
    internal float FallSeconds => _fallAge;
    public float? ContactAge => _primary is { Touched: true } body ? body.ContactAge : null;
    /// <summary>A live attempt that has run its course without reaching him: the lunge was not enough.</summary>
    public bool FellShort => _live && _primary is { Touched: false, ApproachAge: > 0.34f };
    public bool Gripping => _primary is not null && (_primary.Left.Held || _primary.Right.Held);
    public Vector3 RunnerTravel => _runner.Travel;
    public Vector3 DefenderTravel => _primary?.Travel ?? Vector3.Zero;
    internal int BodyCount => _bodies.Count;

    internal static int CapsuleCount => Capsules.Length;

    internal (Vector3 A, Vector3 B, float Radius) Capsule(int body, int index)
    {
        (int a, int b, float radius) = Capsules[index];
        return (_bodies[body].Pos[a], _bodies[body].Pos[b], radius);
    }

    /// <summary>Body 0 is the carrier, 1 the first tackler, then whoever joined.</summary>
    internal BodyReadout Read(int index)
    {
        Body body = _bodies[index];
        body.MeasureMotion(out Vector3 center, out Vector3 drift, out _, out _);
        (Vector3? left, Vector3? right) = body.PlantedFeet;
        return new BodyReadout(body.Actor, body.Plan, body.Assist, body.Carrier || body.Touched, center, drift,
            body.Carrier ? center : ContactSpot(body), Hand(body.Left, WristL), Hand(body.Right, WristR), left, right,
            body.Hold[LegRegion], body.Hold[TorsoRegion], body.Hold[ArmRegion], body.Tone);

        HandReadout Hand(in Grip grip, int wrist) => new(body.Pos[wrist], grip.Goal, grip.Aim, grip.Held);
    }

    public bool Involves(ContactActor actor) => Find(actor) is not null;

    private Body? Find(ContactActor actor)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            if (_bodies[i].Actor == actor)
            {
                return _bodies[i];
            }
        }

        return null;
    }

    public static TackleFacts FactsFor(ContactActor runner, PlayerSnapshot run, ContactActor? defender,
        PlayerSnapshot? hit, ulong seed, TackleOutcome outcome = TackleOutcome.Completed, float carrierBalance = 1f,
        float tacklerBalance = 1f, int bodies = 0)
    {
        TackleAthlete carrier = runner.Athlete(run, carrierBalance);
        TackleAthlete tackler = defender is not null && hit is not null
            ? defender.Athlete(hit, tacklerBalance)
            : carrier with { Position = carrier.Position - carrier.Forward };
        return new TackleFacts(carrier, tackler, outcome, runner.BallInLeftArm, bodies, carrierBalance < 0.5f, seed);
    }

    /// <summary>Brings a further defender into the same interaction, in a part nobody else already plays.</summary>
    public void Join(ContactActor actor, in TackleFacts facts)
    {
        if (_bodies.Count >= _tuning.MaximumBodies || Involves(actor))
        {
            return;
        }

        bool low = false, high = false;
        for (int i = 1; i < _bodies.Count; i++)
        {
            low |= _bodies[i].Plan.Height == ContactHeight.Low;
            high |= _bodies[i].Plan.Height != ContactHeight.Low;
        }

        AssistRole role = TackleSelection.Assist(facts, low, high, Stage >= TackleStage.Takedown);
        (TackleFamily family, ContactHeight height) = role switch
        {
            AssistRole.LowWrap or AssistRole.LegCollect => (TackleFamily.LowWrap, ContactHeight.Low),
            AssistRole.SideDrive => (TackleFamily.Side, ContactHeight.Mid),
            AssistRole.RearPush => (TackleFamily.Hit, ContactHeight.High),
            AssistRole.Strip => (TackleFamily.Strip, ContactHeight.Mid),
            AssistRole.HighWrap => (TackleFamily.Wrap, ContactHeight.High),
            _ => (TackleFamily.Hit, ContactHeight.Mid)
        };
        var body = new Body(actor, facts.Tackler, _runner)
        {
            Plan = new TacklePlan(family, height, TackleSelection.LeftShoulder(facts), TackleSelection.Classify(facts.Bearing),
                facts.Intensity * 0.7f, 0f),
            Assist = role
        };
        _bodies.Add(body);
        actor.BeginTackleContact(leftTuck: false);
        if (_downCommitted)
        {
            actor.StartPhysicsTackle(defender: true, leftTuck: false);
        }

        StartStrike(body);
    }

    /// <summary>One man starts getting up. The rest keep settling without him; a pile without its runner is over.</summary>
    public bool Leave(ContactActor actor)
    {
        if (actor == Runner || Find(actor) is not { } body)
        {
            return false;
        }

        _bodies.Remove(body);
        _risen.Add(actor);
        return true;
    }

    /// <summary>The fall he is already in and how far; set before <see cref="TakeDown"/>. Null to pick one for him.</summary>
    public (string Clip, float At)? Fall { get; set; }

    /// <summary>The committed balance of a live wrapped carrier: his posture sags as it drains.</summary>
    public void SetCarrierBalance(float balance) => _carrierBalance = Mathf.Clamp(balance, 0f, 1f);

    /// <summary>
    /// The down is committed. From here nobody is steered by the simulation: the pair finishes the hit, fights for a
    /// beat that depends on who is winning, and falls the way its momentum takes it.
    /// </summary>
    public void TakeDown()
    {
        if (_downCommitted)
        {
            return;
        }

        _downCommitted = true;
        _live = false;
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            body.Actor.StartPhysicsTackle(defender: !body.Carrier, leftTuck: body.Carrier && _leftTuck);
        }

        _common = PairVelocity();
        if (_primary is null)
        {
            BeginFall();
            // Starting the clip put its first frame on the bones; the body is still where it was.
            Push();
        }
    }

    /// <summary>The carrier got away, or the bump is over: every body eases back into its own animation.</summary>
    public void Release()
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            _bodies[i].Actor.EndTackleContact(_tuning.ReleaseFadeSeconds);
        }

        _settled = true;
    }

    public float MinimumBodyClearanceMeters()
    {
        if (_primary is null)
        {
            return 1f;
        }

        float gap = float.PositiveInfinity;
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j < 4; j++)
            {
                (int a0, int a1, float ra) = Capsules[i];
                (int b0, int b1, float rb) = Capsules[j];
                float distance = SegmentSegmentDistance(_primary.Pos[a0], _primary.Pos[a1], _runner.Pos[b0], _runner.Pos[b1],
                    out _, out _);
                gap = MathF.Min(gap, distance - ra - rb);
            }
        }

        return gap;
    }

    public void Advance(float seconds)
    {
        if (seconds <= 0f || _settled)
        {
            return;
        }

        seconds = MathF.Min(seconds, 0.1f);
        _age += seconds;
        if (Stage >= TackleStage.Takedown)
        {
            _fallAge += seconds;
        }

        for (int i = 0; i < _bodies.Count; i++)
        {
            _bodies[i].SampleClip(seconds);
        }

        DriveRoots(seconds);
        UpdateStage(seconds);
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            body.PlaceTargets(seconds, plantFeet: Stage != TackleStage.Approach || _live);
            UpdateInfluence(body);
            if (!body.Carrier)
            {
                AimGrips(body, seconds);
            }
        }

        _accumulator += seconds;
        int steps = (int)(_accumulator / Substep + 1e-3f);
        for (int step = 0; step < steps; step++)
        {
            StepPhysics(Substep, (step + 1f) / steps);
        }

        _accumulator = MathF.Max(0f, _accumulator - steps * Substep);
        TrackSettling(seconds);
        Push();
    }

    // ---------------------------------------------------------------- roots and stages

    private Vector3 PairVelocity()
    {
        Vector3 momentum = Vector3.Zero;
        float mass = 0f;
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            if (body.Carrier || body.Touched)
            {
                momentum += body.RootVelocity * body.Mass;
                mass += body.Mass;
            }
        }

        return mass > 0f ? momentum / mass : Vector3.Zero;
    }

    /// <summary>Where a tackler's hips belong around the carrier: a body's depth away, with the head to one side.</summary>
    private Vector3 ContactSpot(Body tackler)
    {
        Vector3 out_ = tackler.Bearing;
        float gap = (tackler.Plan.Family switch
        {
            TackleFamily.LowWrap => 0.70f,
            TackleFamily.Dive => 0.86f,
            TackleFamily.Shoestring => 1.15f,
            TackleFamily.RearDrag => 0.50f,
            TackleFamily.Side => 0.56f,
            TackleFamily.Hit => 0.56f,
            _ => 0.58f
        }) * (0.5f * (tackler.Scale + _runner.Scale));
        Vector3 facing = -out_;
        Vector3 left = Vector3.Up.Cross(facing);
        float aside = tackler.Plan.Family switch
        {
            TackleFamily.RearDrag => 0.10f,
            TackleFamily.Dive or TackleFamily.Shoestring => 0.16f,
            _ => 0.17f
        };
        return _runner.Root + out_ * gap + left * (tackler.Plan.LeftShoulder ? -aside : aside);
    }

    private void DriveRoots(float dt)
    {
        _runner.RideRoot(dt, _live);
        if (!_live && Stage == TackleStage.Approach)
        {
            // Nothing has touched him yet, so he keeps running.
            _runner.RootVelocity *= Mathf.Exp(-0.5f * dt);
        }

        for (int i = 1; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            body.RideRoot(dt, _live);
            // A tackler leads his man: he arrives on the side he came from, not in the space the runner has just left.
            // While play is live the committed points can pass through one another; two bodies work their way round.
            if (body.Touched)
            {
                // Which side he is really on decides, once the bodies have met; within a shoulder's width it is a detail.
                float turn = TackleSelection.SignedAngle(body.Bearing,
                    TackleSelection.Flat(body.Pos[Pelvis] - _runner.Pos[Pelvis]));
                float beyond = turn - Mathf.Clamp(turn, -0.6f, 0.6f);
                body.Bearing = body.Bearing.Rotated(Vector3.Up, Mathf.Clamp(beyond, -7f * dt, 7f * dt));
                Vector3 committed = TackleSelection.Flat(body.Actor.Root.GlobalPosition - _runner.Root);
                if (_live && committed.LengthSquared() > 0.35f * 0.35f)
                {
                    // Carried past, he works his way back round to where the play has him, so letting go is no jump.
                    float back = TackleSelection.SignedAngle(body.Bearing, committed);
                    body.Bearing = body.Bearing.Rotated(Vector3.Up, Mathf.Clamp(back, -WorkRound * dt, WorkRound * dt));
                }
            }
            else if (_live)
            {
                float turn = TackleSelection.SignedAngle(body.Bearing,
                    TackleSelection.Flat(body.Actor.Root.GlobalPosition - _runner.Root));
                body.Bearing = body.Bearing.Rotated(Vector3.Up, Mathf.Clamp(turn, -2.6f * dt, 2.6f * dt));
            }

            Vector3 spot = ContactSpot(body);
            Vector3 gap = TackleSelection.Flat(spot - body.Root);
            float distance = gap.Length();
            Vector3 toward = distance > 1e-3f ? gap / distance : Vector3.Zero;
            float closing = MathF.Max((body.RootVelocity - _runner.RootVelocity).Dot(toward), _tuning.LungeSpeed);
            // He squares his chest to the man, but his hips keep some of the run they are both still in.
            Vector3 facing = -body.Bearing;
            Vector3 going = _runner.RootVelocity;
            float alongside = Mathf.Clamp(TackleSelection.SignedAngle(facing, going) * 0.4f, -0.6f, 0.6f) *
                TackleSelection.Smooth(1.5f, 4.5f, going.Length());
            float yaw = Mathf.Atan2(facing.X, facing.Z) + (going.Dot(facing) > -0.5f * going.Length() ? alongside : 0f);
            body.Yaw = Mathf.RotateToward(body.Yaw, yaw, (body.Touched ? 6f : 10f) * dt);
            if (body.Touched)
            {
                body.ContactAge += dt;
                if (!_live)
                {
                    body.RootVelocity = _runner.RootVelocity + (gap * 9f).LimitLength(2.2f);
                }
                else
                {
                    body.WarpToward(spot, 6f * dt, _tuning.MaximumWarpMeters);
                }

                continue;
            }

            float eta = distance / closing;
            body.TimeStrike(eta);
            if (_live)
            {
                body.WarpToward(spot, closing * dt, _tuning.MaximumWarpMeters);
            }
            else
            {
                Vector3 wish = _runner.RootVelocity + toward * closing;
                body.RootVelocity = body.RootVelocity.MoveToward(wish, 60f * dt);
            }

            body.ApproachAge += dt;
            bool bumped = body.ApproachAge > 0.02f && TrunkGap(body, _runner) < 0.015f;
            if (distance < closing * dt + 0.015f || bumped)
            {
                Touch(body);
            }
        }

        if (!_live && Stage == TackleStage.Engaged)
        {
            // Both men still push from their feet; whoever has the better of it moves the pile.
            float mass = _runner.Mass;
            Vector3 drive = _runner.Forward * (_runner.Mass * _runner.Strength * _facts.Carrier.Balance);
            for (int i = 1; i < _bodies.Count; i++)
            {
                if (_bodies[i].Touched)
                {
                    mass += _bodies[i].Mass;
                    drive += _bodies[i].Forward * (_bodies[i].Mass * _bodies[i].Strength);
                }
            }

            _common += drive * (_tuning.LegDriveAcceleration / mass) * dt;
            _common *= Mathf.Exp(-_tuning.EngagedDrag * dt);
            float follow = 1f - Mathf.Exp(-dt / _tuning.MomentumBlendSeconds);
            _runner.RootVelocity = _runner.RootVelocity.Lerp(_common, follow);
        }

        for (int i = 0; !_live && i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            Vector3 braked = Brake(body, body.RootVelocity, body.Root, dt);
            body.RootVelocity += braked;
            if (body.Carrier)
            {
                _common += braked;
            }

            body.Root += body.RootVelocity * dt;
        }
    }

    /// <summary>
    /// The spot is where the simulation put it. Feet, knees and turf bring the pile to a stop within
    /// <see cref="TackleTuning.MaximumCarryMeters"/> of it, however fast it arrived: the change of speed that does so.
    /// </summary>
    private Vector3 Brake(Body body, Vector3 velocity, Vector3 at, float dt)
    {
        float speed = velocity.Length();
        if (speed < 0.05f)
        {
            return Vector3.Zero;
        }

        Vector3 direction = velocity / speed;
        float left = _tuning.MaximumCarryMeters - TackleSelection.Flat(at - body.Actor.Root.GlobalPosition).Dot(direction);
        float needed = speed * speed / (2f * MathF.Max(0.15f, left));
        return needed < 4f ? Vector3.Zero : direction * -MathF.Min(speed, MathF.Min(needed, 34f) * dt);
    }

    /// <summary>First real contact for one tackler: momentum is shared from here, and the hit lands on the bodies.</summary>
    private void Touch(Body body)
    {
        body.Touched = true;
        body.ContactAge = 0f;
        body.EndStrikeTiming();
        Vector3 push = TackleSelection.Flat(_runner.Root - body.Root);
        push = push.LengthSquared() > 1e-4f ? push.Normalized() : body.Forward;
        Vector3 relative = body.RootVelocity - _runner.RootVelocity;
        float closing = MathF.Max(0f, relative.Dot(push));
        float share = body.Mass / (body.Mass + _runner.Mass);
        float hit = Mathf.Clamp(closing, 0f, 12f) * share;
        int height = body.Plan.Height switch { ContactHeight.Low => KneeL, ContactHeight.High => Chest, _ => Spine };
        Vector3 point = height == KneeL
            ? _runner.Pos[HipL].Lerp(_runner.Pos[HipR], 0.5f).Lerp(_runner.Pos[KneeL].Lerp(_runner.Pos[KneeR], 0.5f), 0.6f)
            : height == Spine ? _runner.Pos[Pelvis].Lerp(_runner.Pos[Spine], 0.6f) : _runner.Pos[Spine].Lerp(_runner.Pos[Chest], 0.6f);
        point -= push * 0.12f;
        // The struck region goes first; the constraint solver passes the shock on to the rest of him over a few frames.
        Vector3 blow = (push + Vector3.Up * 0.12f) * (hit * _tuning.ImpactResponse);
        for (int i = 0; i < Count; i++)
        {
            float reach = _runner.Pos[i].DistanceTo(point);
            _runner.Vel[i] += blow * Mathf.Exp(-reach * reach / 0.075f);
        }

        Vector3 recoil = -push * (closing * (1f - share) * _tuning.ImpactResponse * 0.45f);
        body.Vel[Chest] += recoil;
        body.Vel[ShoulderL] += recoil;
        body.Vel[ShoulderR] += recoil;
        _common = _live ? _runner.RootVelocity : PairVelocity();
        _onImpact?.Invoke(new TackleImpact(TackleImpactPart.Pads, point, relative, closing, true));
        if (body == _primary && Stage == TackleStage.Approach)
        {
            Stage = TackleStage.Engaged;
            if (!ContactAnimationPlan.IsDive(_runner.Actor.PlayingClip))
            {
                _runner.Actor.PlayTackleClip(ContactAnimationPlan.LegDrive, 0f, 0.12f,
                    Mathf.Clamp(_common.Length() / 2.4f, 0.75f, 1.5f), ContactAnimationPlan.CarryProtect);
            }
        }
    }

    private void UpdateStage(float dt)
    {
        if (Stage == TackleStage.Approach && !_live && _primary is { } late && late.ApproachAge > 0.6f)
        {
            Touch(late);
        }

        if (Stage == TackleStage.Engaged && _primary is { } body)
        {
            body.LoopWrap(_common.Length());
            if (_downCommitted && body.ContactAge >= MathF.Max(_tuning.MinimumEngageSeconds, Plan.EngageSeconds))
            {
                BeginFall();
            }
        }
    }

    private void BeginFall()
    {
        Stage = TackleStage.Takedown;
        _fallAge = 0f;
        _common = PairVelocity();
        bool left = false;
        if (Fall is { } fall)
        {
            // He is off his base already and moving like it; nothing has to tip him.
            Finish = TackleFinish.SoloFall;
            _topple = _common.LengthSquared() > 0.5f ? _common.Normalized() : _facts.Travel;
            _runner.Actor.PlayTackleClip(fall.Clip, fall.At, 0.04f, 1f, ContactAnimationPlan.FallForward);
            return;
        }

        if (_primary is null)
        {
            // Sent backward he goes over his heels; otherwise he pitches the way he was running.
            Finish = _common.Dot(_facts.Carrier.Forward) < -0.6f ? TackleFinish.DriveBack : TackleFinish.SoloFall;
        }
        else
        {
            (TackleFinish finish, left) = TackleSelection.Finish(_facts, Plan, _common);
            // One man high and one round the legs is its own fall, whoever is winning.
            Finish = Plan.Height != ContactHeight.Low && _bodies.Exists(static body =>
                body is { Assist: not null, Touched: true, Plan.Height: ContactHeight.Low }) ? TackleFinish.Gang : finish;
        }

        Vector3 travel = _common.LengthSquared() > 0.5f ? _common.Normalized() : _facts.Travel;
        Vector3 push = _primary is null ? travel : TackleSelection.Flat(_runner.Root - _primary.Root).Normalized();
        _topple = Finish switch
        {
            TackleFinish.DriveBack or TackleFinish.Stonewall or TackleFinish.Gang => push,
            TackleFinish.SideRoll or TackleFinish.TwistDown => (push * 1.2f + travel * 0.7f).Normalized(),
            _ => travel
        };
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            // A diver is already going to ground; his own clip ends there, a finish would stand him up again.
            bool diving = !body.Carrier && body.Plan.Family is TackleFamily.Dive or TackleFamily.Shoestring;
            if (diving)
            {
                body.Actor.SetTackleClipSpeed(1f);
                continue;
            }

            body.Actor.PlayTackleClip(ContactAnimationPlan.FinishClip(Finish.Value, left, body.Carrier, body.Assist is not null),
                0f, 0.09f, _tuning.FinishSpeed,
                body.Carrier ? ContactAnimationPlan.FallForward : ContactAnimationPlan.TackleDive);
            // Feet that no longer keep up are what tips a runner over: the trunk keeps its speed, the legs lose theirs.
            float tip = _tuning.ToppleSpeed * (body.Carrier ? 1f : 0.45f);
            for (int k = 0; k < Count; k++)
            {
                float height = Mathf.Clamp(body.Pos[k].Y / (1.6f * body.Scale), 0f, 1.1f);
                body.Vel[k] += _topple * (tip * (height - 0.45f));
            }
        }

        if (Finish == TackleFinish.TwistDown)
        {
            float spin = (left ? -1f : 1f) * _tuning.TwistRadiansPerSecond;
            Vector3 center = _runner.Pos[Pelvis];
            for (int i = 0; i < Math.Min(2, _bodies.Count); i++)
            {
                for (int k = 0; k < Count; k++)
                {
                    _bodies[i].Vel[k] += new Vector3(0f, spin, 0f).Cross(TackleSelection.Flat(_bodies[i].Pos[k] - center));
                }
            }
        }
    }

    /// <summary>How long each region stays on its feet once balance goes: (pelvis, torso, legs) in seconds.</summary>
    private static (float Pelvis, float Torso, float Legs) Collapse(TackleFinish? finish, bool carrier) => finish switch
    {
        // The runner's legs go first; a tackler who is winning rides him down and lands on top.
        TackleFinish.DriveBack or TackleFinish.Gang => carrier ? (0.30f, 0.28f, 0.20f) : (0.42f, 0.38f, 0.34f),
        TackleFinish.FallForward => carrier ? (0.30f, 0.28f, 0.20f) : (0.30f, 0.32f, 0.24f),
        TackleFinish.SideRoll => carrier ? (0.28f, 0.26f, 0.18f) : (0.42f, 0.38f, 0.34f),
        TackleFinish.RearDrag => carrier ? (0.32f, 0.32f, 0.24f) : (0.28f, 0.32f, 0.20f),
        TackleFinish.LowCollapse => carrier ? (0.24f, 0.28f, 0.14f) : (0.28f, 0.30f, 0.22f),
        TackleFinish.TwistDown => carrier ? (0.28f, 0.26f, 0.20f) : (0.38f, 0.36f, 0.30f),
        TackleFinish.Stonewall => carrier ? (0.36f, 0.32f, 0.26f) : (0.44f, 0.40f, 0.36f),
        TackleFinish.DefenderUnder => carrier ? (0.32f, 0.30f, 0.24f) : (0.26f, 0.26f, 0.20f),
        _ => (0.30f, 0.28f, 0.22f)
    };

    private void UpdateInfluence(Body body)
    {
        float settleIn = Mathf.Clamp(_age / 0.10f, 0f, 1f);
        switch (Stage)
        {
            case TackleStage.Approach:
                body.SetFollow(48f, 44f, 38f, 46f, 40f);
                body.SetHold(1f, 1f, 1f, 1f, 1f);
                body.Tone = 0f;
                break;
            case TackleStage.Engaged:
                {
                    float recover = body.Touched || body.Carrier ? Mathf.SmoothStep(0f, 1f,
                        Mathf.Clamp((body.Carrier ? _primary!.ContactAge : body.ContactAge) / 0.22f, 0f, 1f)) : 1f;
                    float sag = body.Carrier && _live ? Mathf.Clamp((_carrierBalance - 0.35f) / 0.5f, 0.35f, 1f) : 1f;
                    body.SetFollow(Mathf.Lerp(17f, 26f, recover), Mathf.Lerp(8f, 17f, recover), Mathf.Lerp(6f, 14f, recover),
                        36f, 20f);
                    body.SetHold(1f, 0.55f + 0.45f * sag, 1f, 1f, 1f);
                    body.Tone = 0.5f;
                    break;
                }
            default:
                {
                    (float pelvis, float torso, float legs) = Collapse(Finish, body.Carrier);
                    float down = MathF.Max(0f, _fallAge - (body.Touched || body.Carrier ? 0f : 0.05f));
                    body.SetFollow(20f, 14f, 10f, 26f, 14f);
                    body.SetHold(Fade(down, pelvis), Fade(down, torso), Fade(down, torso * 1.15f), Fade(down, legs), Fade(down, torso));
                    // On the turf the muscles let go, but never to nothing: a tackled man is still bracing.
                    // A man lying on another never touches it, so a fall that has run its time counts as landed too.
                    body.Rested = MathF.Max(0f, MathF.Max(body.GroundedAt < 0f ? 0f : _age - body.GroundedAt, _fallAge - 0.65f));
                    body.Tone = body.Rested <= 0f ? 1f
                        : Mathf.Lerp(0.8f, _tuning.RestingTone, Mathf.Clamp(body.Rested / 0.45f, 0f, 1f));
                    break;
                }
        }

        body.Settle = settleIn;

        static float Fade(float age, float seconds) => 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp(age / seconds, 0f, 1f));
    }

    // ---------------------------------------------------------------- hands

    /// <summary>
    /// Picks where each hand goes on the carrier this frame. The hands close around the far side of him as far as the
    /// arms allow; a point out of reach slides back toward the near side rather than stretching the arm.
    /// </summary>
    private void AimGrips(Body body, float dt)
    {
        if (!body.Plan.Grips || !body.Touched && body.ApproachAge < 0.02f)
        {
            body.Left.Aim = body.Right.Aim = 0f;
            return;
        }

        float reaching = body.Touched ? 1f : Mathf.Clamp(1f - body.StrikeEta / 0.13f, 0f, 1f);
        float letGo = 1f;
        if (Stage >= TackleStage.Takedown)
        {
            float grounded = _runner.GroundedAt < 0f ? 0f : _age - _runner.GroundedAt;
            letGo = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp((grounded - _tuning.GripHoldOnTurfSeconds) / 0.3f, 0f, 1f));
        }

        AimGrip(body, ref body.Left, ShoulderL, ElbowL, WristL, left: true, reaching * letGo, dt);
        AimGrip(body, ref body.Right, ShoulderR, ElbowR, WristR, left: false, reaching * letGo, dt);
    }

    private void AimGrip(Body body, ref Grip grip, int shoulder, int elbow, int wrist, bool left, float weight, float dt)
    {
        bool nearHand = left == body.Plan.LeftShoulder;
        TackleFamily family = body.Plan.Family;
        if (family == TackleFamily.Shoestring && !nearHand || weight <= 0.01f)
        {
            grip.Aim = Mathf.MoveToward(grip.Aim, 0f, dt * 6f);
            grip.Held &= weight > 0.01f;
            return;
        }

        (int a, int b, float along, float radius) = family switch
        {
            TackleFamily.Shoestring => (_runner.Pos[AnkleL].DistanceSquaredTo(body.Pos[wrist]) <
                _runner.Pos[AnkleR].DistanceSquaredTo(body.Pos[wrist]) ? KneeL : KneeR, -1, 0.72f, 0.085f),
            TackleFamily.Strip when !nearHand => (-2, -2, 0f, 0f),
            _ => body.Plan.Height switch
            {
                ContactHeight.Low => (-3, -3, 0.45f, 0.205f),
                ContactHeight.High => (Spine, Chest, 0.40f, 0.235f),
                _ => (Pelvis, Spine, 0.45f, 0.230f)
            }
        };
        Vector3 center;
        Vector3 axis;
        if (a == -2)
        {
            // The ball: punched down and through, never closer than the arm holding it allows.
            center = _runner.Pos[_leftTuck ? WristL : WristR];
            axis = Vector3.Up;
        }
        else if (a == -3)
        {
            Vector3 hips = _runner.Pos[HipL].Lerp(_runner.Pos[HipR], 0.5f);
            Vector3 knees = _runner.Pos[KneeL].Lerp(_runner.Pos[KneeR], 0.5f);
            center = hips.Lerp(knees, along);
            axis = SafeNorm(hips - knees, Vector3.Up);
        }
        else
        {
            int end = b == -1 ? a == KneeL ? AnkleL : AnkleR : b;
            center = _runner.Pos[a].Lerp(_runner.Pos[end], along);
            axis = SafeNorm(_runner.Pos[a] - _runner.Pos[end], Vector3.Up) * (b == -1 ? 1f : -1f);
        }

        radius *= _runner.Scale;
        Vector3 toward = body.Pos[Chest].Lerp(body.Pos[Spine], 0.4f) - center;
        toward = SafeNorm(toward - axis * toward.Dot(axis), body.Forward * -1f);
        Vector3 around = axis.Cross(toward);
        Vector3 ownLeft = SafeNorm(body.Pos[ShoulderL] - body.Pos[ShoulderR], Vector3.Right);
        float side = (around.Dot(ownLeft) >= 0f ? 1f : -1f) * (left ? 1f : -1f);
        float arm = body.UpperArm + body.Forearm;
        // Each hand sits a little above or below the other, the way a real clasp does.
        Vector3 lift = axis * ((left ? 0.035f : -0.045f) * _runner.Scale);
        Vector3 goal = center;
        float reachable = 0f;
        for (float angle = 2.55f; angle >= 0.6f; angle -= 0.35f)
        {
            goal = center + (toward * Mathf.Cos(angle) + around * (side * Mathf.Sin(angle))) * radius + lift;
            // The forearm has to come round the body, so a point behind him costs more arm than the straight line.
            float cost = body.Pos[shoulder].DistanceTo(goal) + MathF.Max(0f, angle - 1.4f) * 0.075f;
            if (cost < arm * 0.97f)
            {
                reachable = 1f;
                break;
            }
        }

        if (reachable == 0f)
        {
            float over = body.Pos[shoulder].DistanceTo(goal) - arm;
            reachable = 1f - Mathf.Clamp(over / 0.30f, 0f, 1f);
        }

        // Smoothed in the carrier's own space: a hand that has him goes wherever he goes.
        grip.Offset = grip.Aim <= 0.02f ? goal - center
            : grip.Offset.Lerp(goal - center, 1f - Mathf.Exp(-(grip.Held ? 7f : 30f) * dt));
        grip.Goal = center + grip.Offset;
        grip.Velocity = _runner.Vel[Spine];
        grip.Aim = Mathf.MoveToward(grip.Aim, weight * reachable, dt * 14f);
        float miss = body.Pos[wrist].DistanceTo(grip.Goal);
        if (!grip.Held && body.Touched && miss < 0.09f && grip.Aim > 0.3f)
        {
            grip.Held = true;
        }
        else if (grip.Held && miss > _tuning.GripBreakMeters)
        {
            // Pulled past what the hand can hold: it slips, and has to find him again.
            grip.Held = false;
            grip.Aim *= 0.4f;
        }
    }

    // ---------------------------------------------------------------- solver

    private void StepPhysics(float h, float blend)
    {
        bool falling = Stage >= TackleStage.Takedown;
        if (falling && _fallAge > 0.34f)
        {
            RollApart(h);
            for (int i = 0; i < _risen.Count; i++)
            {
                MakeRoom(TackleSelection.Flat(_risen[i].Root.GlobalPosition));
            }
        }

        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            FollowClip(body, h, blend);
            FollowMuscles(body, h, blend);
            if (!_live)
            {
                Vector3 braked = Brake(body, TackleSelection.Flat(body.Drift()), TackleSelection.Flat(body.Pos[Pelvis]), h);
                for (int k = 0; k < Count; k++)
                {
                    body.Vel[k] += braked;
                }
            }

            for (int k = 0; k < Count; k++)
            {
                body.Prev[k] = body.Pos[k];
                body.Vel[k].Y -= Gravity * (1f - body.Hold[RegionOf[k]]) * h;
                body.Pos[k] += body.Vel[k] * h;
            }
        }

        for (int iteration = 0; iteration < ConstraintIterations; iteration++)
        {
            for (int i = 0; i < _bodies.Count; i++)
            {
                Body body = _bodies[i];
                SolveSkeleton(body);
                SolveAnatomicalJointLimits(body);
                if (falling)
                {
                    SolveSelfCollisions(body);
                }

                if (body.Carrier)
                {
                    SolveBallTuck(body);
                }
            }

            for (int i = 1; i < _bodies.Count; i++)
            {
                if (_bodies[i].Touched)
                {
                    SolveGrips(_bodies[i]);
                }
            }

            // Trunks every pass, so nobody is ever pressed through a man; loose limbs every other one.
            for (int i = 0; i < _bodies.Count; i++)
            {
                for (int j = i + 1; j < _bodies.Count; j++)
                {
                    ResolvePair(_bodies[i], _bodies[j], (iteration & 1) == 1 ? Capsules.Length : TrunkCapsules);
                }
            }

            for (int i = 0; i < _bodies.Count; i++)
            {
                Body body = _bodies[i];
                for (int k = 0; k < Count; k++)
                {
                    body.Pos[k].Y = MathF.Max(body.Pos[k].Y, body.Radii[k]);
                }
            }
        }

        for (int i = 0; i < _bodies.Count; i++)
        {
            SettleLimbs(_bodies[i]);
            FinishStep(_bodies[i], h);
        }
    }

    /// <summary>Muscles working against the ground: the body follows its clip in world space while it can stand.</summary>
    private static void FollowClip(Body body, float h, float blend)
    {
        for (int k = 0; k < Count; k++)
        {
            int region = RegionOf[k];
            float hold = body.Hold[region];
            if (hold <= 0.01f)
            {
                continue;
            }

            float rate = body.Follow[region] * hold * Mathf.Lerp(0.55f, 1f, body.Settle);
            Vector3 goal = body.TargetFrom[k].Lerp(body.Target[k], blend);
            Vector3 error = (goal - body.Pos[k]).LimitLength(0.45f);
            // Implicit spring-damper: stable at any stiffness, critically damped, and it leads a moving target.
            float denominator = 1f + 2f * rate * h + rate * rate * h * h;
            body.Vel[k] += (rate * rate * error + 2f * rate * (body.TargetVelocity[k] - body.Vel[k])) * (h / denominator);
        }
    }

    /// <summary>
    /// Muscles working against the body itself: limbs keep the clip's shape around the tumbling trunk, the arms tuck,
    /// reach and brace. Whatever they do is balanced over the whole body, so nobody can propel himself in the air.
    /// </summary>
    private void FollowMuscles(Body body, float h, float blend)
    {
        Array.Clear(_dv);
        body.MeasureMotion(out Vector3 center, out Vector3 drift, out Vector3 spin, out Basis inverseInertia);
        bool any = false;
        if (body.Tone > 0.01f)
        {
            Basis now = TrunkFrame(body.Pos);
            Basis clip = TrunkFrame(body.Target);
            Basis turn = now * clip.Transposed();
            // Legs hang from the hips and arms from the ribs: asked for relative to those, a clip's limb is always one
            // the joint can reach, however the trunk between them is bent.
            Basis hips = PartFrame(body.Pos, Pelvis, Spine, HipL, HipR) * PartFrame(body.Target, Pelvis, Spine, HipL, HipR).Transposed();
            Basis ribs = PartFrame(body.Pos, Spine, Chest, ShoulderL, ShoulderR) *
                PartFrame(body.Target, Spine, Chest, ShoulderL, ShoulderR).Transposed();
            float lying = Mathf.Clamp(body.Rested / 0.18f, 0f, 1f);
            for (int k = 0; k < Count; k++)
            {
                if (k == Spine)
                {
                    continue;
                }

                float rate = body.Tone * RegionOf[k] switch
                {
                    PelvisRegion or TorsoRegion => _tuning.TrunkTone,
                    HeadRegion => _tuning.NeckTone,
                    LegRegion => _tuning.LegTone,
                    _ => _tuning.ArmTone
                };
                Vector3 goal = RegionOf[k] switch
                {
                    LegRegion => body.Pos[Pelvis] + hips * (body.Target[k] - body.Target[Pelvis]),
                    ArmRegion or HeadRegion => body.Pos[Chest] + ribs * (body.Target[k] - body.Target[Chest]),
                    _ => body.Pos[Spine] + turn * (body.Target[k] - body.Target[Spine])
                };
                if (RegionOf[k] == LegRegion)
                {
                    // Nobody holds his legs in the air once his trunk is down.
                    goal.Y = Mathf.Lerp(goal.Y, MathF.Min(goal.Y, body.Radii[k] + 0.05f), lying);
                    rate += lying * 7f * Mathf.Clamp((body.Pos[k].Y - 0.35f) / 0.35f, 0f, 1f);
                }

                Vector3 rigid = drift + spin.Cross(body.Pos[k] - center);
                _dv[k] += Spring(goal - body.Pos[k], rigid - body.Vel[k], rate, h, 0.35f);
            }

            any = true;
        }

        Vector3 up = SafeNorm(body.Pos[Chest] - body.Pos[Spine], Vector3.Up);
        Vector3 left = SafeNorm(body.Pos[ShoulderL] - body.Pos[ShoulderR], Vector3.Right);
        Vector3 forward = SafeNorm(left.Cross(up), body.LastForward);
        Vector3 sternum = body.Pos[Spine].Lerp(body.Pos[Chest], 0.35f);
        if (body.Carrier)
        {
            // High and tight, through the whole fall.
            float side = _leftTuck ? 1f : -1f;
            int wrist = _leftTuck ? WristL : WristR;
            int elbow = _leftTuck ? ElbowL : ElbowR;
            float squeeze = Mathf.Lerp(18f, _tuning.BallTuckRate, body.Settle);
            Pull(wrist, sternum + (left * (side * 0.13f) + forward * 0.27f - up * 0.02f) * body.Scale, squeeze);
            Pull(elbow, sternum + (left * (side * 0.31f) + forward * 0.02f - up * 0.17f) * body.Scale, squeeze * 0.8f);
            any = true;
            if (Stage >= TackleStage.Takedown)
            {
                Brace(_leftTuck ? WristR : WristL, _leftTuck ? ElbowR : ElbowL, -side);
            }
        }
        else
        {
            Reach(ref body.Left, WristL);
            Reach(ref body.Right, WristR);
            any |= body.Left.Aim > 0.01f || body.Right.Aim > 0.01f;
            if (Stage >= TackleStage.Takedown)
            {
                if (!body.Left.Held)
                {
                    Brace(WristL, ElbowL, 1f);
                }

                if (!body.Right.Held)
                {
                    Brace(WristR, ElbowR, -1f);
                }
            }
        }

        if (!any)
        {
            return;
        }

        Vector3 momentum = Vector3.Zero;
        Vector3 turning = Vector3.Zero;
        for (int k = 0; k < Count; k++)
        {
            Vector3 p = _dv[k] / body.InvMass[k];
            momentum += p;
            turning += (body.Pos[k] - center).Cross(p);
        }

        Vector3 undoDrift = momentum / body.TotalMass;
        Vector3 undoSpin = inverseInertia * turning;
        // Standing, the feet absorb the reaction; falling, nothing does.
        float free = 1f - body.Hold[LegRegion];
        for (int k = 0; k < Count; k++)
        {
            body.Vel[k] += _dv[k] - (undoDrift + undoSpin.Cross(body.Pos[k] - center)) * free;
        }

        void Pull(int k, Vector3 goal, float rate) =>
            _dv[k] += Spring(goal - body.Pos[k], drift + spin.Cross(body.Pos[k] - center) - body.Vel[k], rate, h, 0.4f);

        void Reach(ref Grip grip, int wrist)
        {
            if (grip.Aim > 0.01f)
            {
                _dv[wrist] += Spring(grip.Goal - body.Pos[wrist], grip.Velocity - body.Vel[wrist],
                    _tuning.ReachRate * grip.Aim, h, 0.5f);
            }
        }

        // A free hand goes out toward the turf it is falling at, then folds under the chest.
        void Brace(int wrist, int elbow, float side)
        {
            float height = sternum.Y;
            float reachOut = Mathf.Clamp((height - 0.30f) / 0.35f, 0f, 1f) * Mathf.Clamp(-body.Vel[Spine].Y / 1.2f, 0f, 1f);
            Vector3 fold = sternum + (left * (side * 0.24f) + forward * 0.26f + up * 0.02f) * body.Scale;
            Vector3 outTo = sternum + (left * (side * 0.30f)) * body.Scale +
                TackleSelection.Flat(drift).LimitLength(3f) * 0.10f + Vector3.Down * (0.42f * body.Scale);
            Vector3 goal = fold.Lerp(outTo, reachOut);
            goal.Y = MathF.Max(0.06f, goal.Y);
            Pull(wrist, goal, _tuning.BraceRate * MathF.Max(0.25f, body.Tone));
            Vector3 bend = sternum + (left * (side * 0.36f) - up * 0.05f - forward * 0.02f) * body.Scale;
            bend.Y = MathF.Max(0.08f, bend.Y);
            Pull(elbow, bend, _tuning.BraceRate * 0.6f * MathF.Max(0.25f, body.Tone));
        }
    }

    private static Vector3 Spring(Vector3 error, Vector3 slip, float rate, float h, float limit) =>
        (rate * rate * error.LimitLength(limit) + 2f * rate * slip) * (h / (1f + 2f * rate * h + rate * rate * h * h));

    private void SolveGrips(Body body)
    {
        bool low = body.Plan.Height == ContactHeight.Low;
        Hold(ref body.Left, WristL);
        Hold(ref body.Right, WristR);
        int hands = (body.Left.Held ? 1 : 0) + (body.Right.Held ? 1 : 0);
        if (hands == 0)
        {
            return;
        }

        // Arms round a man keep the shoulder against him. A tether, not a weld: it only acts past a hug's length.
        Vector3 chest = body.Pos[Spine].Lerp(body.Pos[Chest], 0.6f);
        int far = low ? Pelvis : Spine;
        Vector3 across = chest - _runner.Pos[far];
        float distance = across.Length();
        float slack = (low ? 0.62f : 0.46f) * _runner.Scale;
        if (distance > slack && distance < slack + 0.6f)
        {
            float w = _runner.InvMass[far];
            float wt = 0.4f * body.InvMass[Spine] * 0.4f + 0.6f * body.InvMass[Chest] * 0.6f;
            Vector3 pull = across / distance * ((distance - slack) * 0.10f * hands / (w + wt));
            _runner.Pos[far] += pull * w;
            body.Pos[Spine] -= pull * (body.InvMass[Spine] * 0.4f);
            body.Pos[Chest] -= pull * (body.InvMass[Chest] * 0.6f);
        }

        if (low && Stage >= TackleStage.Takedown)
        {
            ClampDist(_runner, KneeL, KneeR, 0.16f, 0.24f, 0.35f);
        }

        void Hold(ref Grip grip, int wrist)
        {
            if (!grip.Held)
            {
                return;
            }

            Vector3 gap = grip.Goal - body.Pos[wrist];
            float length = gap.Length();
            if (length < 0.02f)
            {
                return;
            }

            // The hand comes to him, and he feels exactly what it pulls with: two men can never lift each other.
            int load = low ? KneeL : Pelvis;
            int other = low ? KneeR : Pelvis;
            float hand = body.InvMass[wrist];
            float held = 0.25f * (_runner.InvMass[load] + _runner.InvMass[other]);
            Vector3 take = gap / length * ((length - 0.02f) * 0.45f * grip.Aim / (hand + held));
            body.Pos[wrist] += take * hand;
            _runner.Pos[load] -= take * (0.5f * _runner.InvMass[load]);
            _runner.Pos[other] -= take * (0.5f * _runner.InvMass[other]);
        }
    }

    private void FinishStep(Body body, float h)
    {
        float inverse = 1f / h;
        bool falling = Stage >= TackleStage.Takedown;
        float airDrag = Mathf.Exp(-0.35f * h);
        float rising = falling ? MathF.Max(MaximumHop, body.Drift().Y) : 0f;
        for (int k = 0; k < Count; k++)
        {
            Vector3 before = body.Vel[k];
            Vector3 velocity = (body.Pos[k] - body.Prev[k]) * inverse * airDrag;
            float hold = body.Hold[RegionOf[k]];
            if (falling)
            {
                // A constraint can never throw a man upward faster than a hard bounce would, and once he has landed
                // being squeezed out of an overlap is not a jump.
                velocity.Y = MathF.Min(velocity.Y, body.Rested > 0.12f ? MathF.Max(0.15f, before.Y + 0.03f)
                    : MathF.Max(1.4f, before.Y + 0.6f));
            }

            float speed = velocity.Length();
            if (speed > 14f)
            {
                velocity *= 14f / speed;
            }

            if (body.Pos[k].Y <= body.Radii[k] + 0.012f && hold < 0.5f)
            {
                LandOn(body, k, before, ref velocity);
                Vector3 slide = TackleSelection.Flat(velocity);
                float along = slide.Length();
                if (along > 0.001f)
                {
                    float grip = along < 1.2f ? _tuning.TurfStaticFriction : _tuning.TurfSlidingFriction;
                    float keep = MathF.Max(0f, along - grip * Gravity * h * (1f - hold)) / along;
                    velocity.X *= keep;
                    velocity.Z *= keep;
                }
            }

            body.Vel[k] = velocity;
        }

        if (falling)
        {
            // Turf and bodies stop a fall; pads on grass do not throw a man back into the air.
            float hop = body.Drift().Y - rising;
            for (int k = 0; hop > 0f && k < Count; k++)
            {
                body.Vel[k].Y -= hop;
            }

            // Going over head first, he pulls his hips down rather than ending up standing on his helmet.
            float inverted = Mathf.Clamp(((body.Pos[Pelvis].Y - body.Pos[Chest].Y) / body.Scale - 0.15f) / 0.25f, 0f, 1f);
            for (int k = 0; inverted > 0f && k < Count; k++)
            {
                if (RegionOf[k] is PelvisRegion or LegRegion)
                {
                    body.Vel[k].Y -= 16f * inverted * h;
                }
            }
        }

        if (body.Rested > 0f)
        {
            // Head or heels still in the air means he has not finished falling, and nothing may hold him there.
            float tall = Mathf.Clamp((MathF.Max(body.Pos[Head].Y, MathF.Max(body.Pos[AnkleL].Y, body.Pos[AnkleR].Y)) /
                body.Scale - 0.50f) / 0.30f, 0f, 1f);
            if (tall > 0f)
            {
                Vector3 over = _topple * (_tuning.ToppleSpeed * 1.6f * tall * h);
                for (int k = 0; k < Count; k++)
                {
                    body.Vel[k] += over * Mathf.Clamp(body.Pos[k].Y - 0.35f, 0f, 1f);
                }
            }

            // Pads, turf and muscle soak up what is left, more as the body comes to rest.
            float still = 1f - 0.9f * tall;
            float damp = Mathf.Exp(-still * _tuning.RestingDamping * Mathf.Clamp(body.Rested / 0.5f, 0f, 1f) * h);
            body.MeasureMotion(out Vector3 center, out Vector3 drift, out Vector3 spin, out _);
            // A man on the turf spreads himself against it: he rolls a little, he does not go head over heels.
            Vector3 braced = spin * Mathf.Exp(-still * _tuning.TumbleDamping * h);
            for (int k = 0; k < Count; k++)
            {
                Vector3 rigid = drift + spin.Cross(body.Pos[k] - center);
                body.Vel[k] = drift + braced.Cross(body.Pos[k] - center) + (body.Vel[k] - rigid) * damp;
                body.Vel[k] *= Mathf.Lerp(1f, damp, 0.35f);
            }
        }
    }

    private void LandOn(Body body, int k, Vector3 before, ref Vector3 velocity)
    {
        float fall = -before.Y;
        if (fall > 1.4f && velocity.Y <= 0.05f)
        {
            velocity.Y = MathF.Min(fall * _tuning.TurfRestitution, 0.4f);
        }
        else if (velocity.Y < 0f)
        {
            velocity.Y = 0f;
        }

        TackleImpactPart? part = k switch
        {
            KneeL or KneeR => TackleImpactPart.Knee,
            HipL or HipR or Pelvis => TackleImpactPart.Hip,
            ShoulderL or ShoulderR or Chest or Spine => TackleImpactPart.Shoulder,
            WristL or WristR or ElbowL or ElbowR => TackleImpactPart.Hand,
            _ => null
        };
        if (part is null || Stage < TackleStage.Takedown)
        {
            return;
        }

        if (part is TackleImpactPart.Hip or TackleImpactPart.Shoulder && body.GroundedAt < 0f)
        {
            body.GroundedAt = _age;
            if (body.Carrier)
            {
                Stage = TackleStage.Ground;
            }
        }

        int bit = 1 << (int)part.Value;
        if ((body.Landed & bit) == 0 && fall > 0.7f)
        {
            body.Landed |= bit;
            _onImpact?.Invoke(new TackleImpact(part.Value, new Vector3(body.Pos[k].X, 0.03f, body.Pos[k].Z),
                TackleSelection.Flat(before), MathF.Sqrt(fall * fall + 0.25f * TackleSelection.Flat(before).LengthSquared()),
                body.Carrier));
        }

        const int slid = 1 << (int)TackleImpactPart.Slide;
        Vector3 along = TackleSelection.Flat(velocity);
        if ((body.Landed & slid) == 0 && part is TackleImpactPart.Hip or TackleImpactPart.Shoulder && along.Length() > 2.2f)
        {
            body.Landed |= slid;
            _onImpact?.Invoke(new TackleImpact(TackleImpactPart.Slide, new Vector3(body.Pos[k].X, 0.03f, body.Pos[k].Z), along,
                along.Length(), body.Carrier));
        }
    }

    /// <summary>Done when every body has really come to rest; the timeout only catches a pile that will not.</summary>
    private void TrackSettling(float dt)
    {
        if (_live || Stage < TackleStage.Takedown)
        {
            return;
        }

        float fastest = 0f;
        bool down = true;
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            down &= body.GroundedAt >= 0f || _fallAge > 1.6f;
            for (int k = 0; k < Count; k++)
            {
                fastest = MathF.Max(fastest, body.Vel[k].LengthSquared());
            }
        }

        _quietSeconds = down && fastest < 0.10f * 0.10f ? _quietSeconds + dt : 0f;
        _settled = _quietSeconds > 0.2f || _fallAge > _tuning.MaximumFallSeconds;
    }

    private void StartStrike(Body body)
    {
        (string clip, float impact) = ContactAnimationPlan.Strike(body.Plan, body.Actor.Clips);
        float distance = TackleSelection.Flat(ContactSpot(body) - body.Root).Length();
        float closing = MathF.Max((body.RootVelocity - _runner.RootVelocity).Dot(
            SafeNorm(TackleSelection.Flat(_runner.Root - body.Root), body.Forward)), _tuning.LungeSpeed);
        float eta = distance / closing;
        body.StrikeImpact = impact;
        body.StrikeEta = eta;
        body.Actor.PlayTackleClip(clip, MathF.Max(0f, impact - eta), 0.07f, 1f, ContactAnimationPlan.TackleWrap);
    }

    private void Push()
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            body.Actor.ApplyPhysicsTacklePose(TackleBodyPose.From(body.Pos, body.LastForward));
        }
    }

    // ---------------------------------------------------------------- anatomy

    private static void SolveSkeleton(Body b)
    {
        Dist(b, Pelvis, HipL, b.PelvisToHip, 1f);
        Dist(b, Pelvis, HipR, b.PelvisToHip, 1f);
        Dist(b, HipL, HipR, b.HipWidth, 1f);

        // The rib cage is one rigid block from the lower spine to the shoulders; the back bends at that joint.
        Dist(b, Chest, ShoulderL, b.ChestToShoulder, 1f);
        Dist(b, Chest, ShoulderR, b.ChestToShoulder, 1f);
        Dist(b, ShoulderL, ShoulderR, b.ShoulderWidth, 1f);
        Dist(b, Spine, Chest, b.RibLength, 1f);
        Dist(b, Spine, ShoulderL, b.SpineToShoulder, 1f);
        Dist(b, Spine, ShoulderR, b.SpineToShoulder, 1f);

        Dist(b, Pelvis, Spine, b.WaistLength, 1f);
        float straight = b.WaistLength + b.RibLength;
        ClampDist(b, Pelvis, Chest, straight * 0.86f, straight, 0.6f);
        // So is the pelvis up to the same joint, exactly as the rig is built; without that it spins under the legs.
        Dist(b, Spine, HipL, b.SpineToHip, 1f);
        Dist(b, Spine, HipR, b.SpineToHip, 1f);
        ClampDist(b, HipL, ShoulderL, b.SideSpine * 0.76f, b.SideSpine * 1.12f, 0.7f);
        ClampDist(b, HipR, ShoulderR, b.SideSpine * 0.76f, b.SideSpine * 1.12f, 0.7f);
        ClampDist(b, HipL, ShoulderR, b.CrossSpine * 0.80f, b.CrossSpine * 1.12f, 0.7f);
        ClampDist(b, HipR, ShoulderL, b.CrossSpine * 0.80f, b.CrossSpine * 1.12f, 0.7f);

        Vector3 hips = SafeNorm(b.Pos[HipL] - b.Pos[HipR], Vector3.Right);
        Vector3 shoulders = SafeNorm(b.Pos[ShoulderL] - b.Pos[ShoulderR], hips);
        if (hips.Dot(shoulders) < 0.82f)
        {
            // About 35 degrees of twist is all a trunk has.
            Vector3 square = (shoulders + hips * 0.65f).Normalized();
            Vector3 middle = (b.Pos[ShoulderL] + b.Pos[ShoulderR]) * 0.5f;
            float half = b.ShoulderWidth * 0.5f;
            b.Pos[ShoulderL] = b.Pos[ShoulderL].Lerp(middle + square * half, 0.35f);
            b.Pos[ShoulderR] = b.Pos[ShoulderR].Lerp(middle - square * half, 0.35f);
        }

        Dist(b, Chest, Head, b.HeadLength, 1f);
        Dist(b, HipL, KneeL, b.Thigh, 1f);
        Dist(b, KneeL, AnkleL, b.Shin, 1f);
        Dist(b, AnkleL, ToeL, b.Foot, 0.95f);
        Dist(b, HipR, KneeR, b.Thigh, 1f);
        Dist(b, KneeR, AnkleR, b.Shin, 1f);
        Dist(b, AnkleR, ToeR, b.Foot, 0.95f);
        Dist(b, ShoulderL, ElbowL, b.UpperArm, 1f);
        Dist(b, ElbowL, WristL, b.Forearm, 1f);
        Dist(b, ShoulderR, ElbowR, b.UpperArm, 1f);
        Dist(b, ElbowR, WristR, b.Forearm, 1f);
    }

    private static void SolveAnatomicalJointLimits(Body b)
    {
        Vector3 pelvisUp = SafeNorm(b.Pos[Spine] - b.Pos[Pelvis], Vector3.Up);
        Vector3 pelvisLeft = SafeNorm(b.Pos[HipL] - b.Pos[HipR], Vector3.Right);
        Vector3 pelvisForward = SafeNorm(pelvisLeft.Cross(pelvisUp), b.LastForward);
        Vector3 chestUp = SafeNorm(b.Pos[Chest] - b.Pos[Spine], Vector3.Up);
        Vector3 chestLeft = SafeNorm(b.Pos[ShoulderL] - b.Pos[ShoulderR], Vector3.Right);
        Vector3 chestForward = SafeNorm(chestLeft.Cross(chestUp), b.LastForward);
        b.LastForward = chestForward;

        EnforceCone(b, Chest, Head, chestUp, 0.62f, 0.75f);
        // The very ranges the rig draws with, so what the solver settles on is what appears.
        var pelvis = new Basis(pelvisForward.Cross(pelvisUp) * -1f, pelvisUp, pelvisForward);
        var ribs = new Basis(chestForward.Cross(chestUp) * -1f, chestUp, chestForward);
        EnforceSwing(b, Spine, Chest, AnatomicalJointLimits.Chest, pelvis, 0.5f);
        EnforceLeg(b, HipL, KneeL, AnkleL, ToeL, AnatomicalJointLimits.ThighL, pelvis * AnatomicalJointLimits.ThighRestL, pelvisForward);
        EnforceLeg(b, HipR, KneeR, AnkleR, ToeR, AnatomicalJointLimits.ThighR, pelvis * AnatomicalJointLimits.ThighRestR, pelvisForward);
        EnforceArm(b, ShoulderL, ElbowL, WristL, AnatomicalJointLimits.ArmL, ribs * AnatomicalJointLimits.ArmRestL, chestForward);
        EnforceArm(b, ShoulderR, ElbowR, WristR, AnatomicalJointLimits.ArmR, ribs * AnatomicalJointLimits.ArmRestR, chestForward);
    }

    private static void EnforceSwing(Body b, int parent, int child, in JointLimit limit, in Basis rest, float stiffness)
    {
        Vector3 vector = b.Pos[child] - b.Pos[parent];
        float length = vector.Length();
        if (length > 0.01f && AnatomicalJointLimits.ClampDirection(limit, rest, vector / length, out Vector3 inside))
        {
            Share(b, parent, child, (b.Pos[parent] + inside * length - b.Pos[child]) * stiffness);
        }
    }

    private static void EnforceLeg(Body b, int hip, int knee, int ankle, int toe, in JointLimit limit, in Basis rest,
        Vector3 pelvisForward)
    {
        EnforceSwing(b, hip, knee, limit, rest, 0.65f);
        Vector3 thigh = SafeNorm(b.Pos[knee] - b.Pos[hip], rest.Y);
        // The hinge is carried by the hip's swing: kneecap forward on a standing leg, up on a leg raised in front.
        Vector3 kneecap = AnatomicalJointLimits.Carry(rest.Y, thigh, -rest.Z);
        EnforceHinge(b, knee, ankle, b.Shin, thigh, -kneecap, 0.60f, 0.62f);

        Vector3 shin = SafeNorm(b.Pos[ankle] - b.Pos[knee], Vector3.Down);
        Vector3 foot = SafeNorm(pelvisForward - shin * pelvisForward.Dot(shin), pelvisForward);
        EnforceCone(b, ankle, toe, (foot * 0.88f + shin * 0.47f).Normalized(), 0.78f, 0.55f);
    }

    private static void EnforceArm(Body b, int shoulder, int elbow, int wrist, in JointLimit limit, in Basis rest,
        Vector3 chestForward)
    {
        // A hand may swing past the hip, but nobody plays with his hands folded behind his back.
        Vector3 hand = b.Pos[wrist] - b.Pos[Spine];
        Vector3 outward = SafeNorm(b.Pos[shoulder] - b.Pos[shoulder == ShoulderL ? ShoulderR : ShoulderL], rest.Y);
        float behind = hand.Dot(chestForward) + 0.7f * MathF.Max(0f, hand.Dot(outward));
        if (behind < 0f)
        {
            Share(b, elbow, wrist, (chestForward + outward * 0.4f) * (-0.35f * behind));
        }

        EnforceSwing(b, shoulder, elbow, limit, rest, 0.55f);
        Vector3 upper = SafeNorm(b.Pos[elbow] - b.Pos[shoulder], rest.Y);
        EnforceHinge(b, elbow, wrist, b.Forearm, upper, AnatomicalJointLimits.Carry(rest.Y, upper, -rest.Z), 4.5f, 0.55f);
    }

    /// <summary>
    /// A knee or an elbow bends one way only. The joint above may roll the hinge a little, which lets the bend point
    /// <paramref name="roll"/> (a tangent) to either side; a straight limb has no side to speak of.
    /// </summary>
    private static void EnforceHinge(Body b, int joint, int end, float length, Vector3 upper, Vector3 bends, float roll,
        float stiffness)
    {
        Vector3 vector = b.Pos[end] - b.Pos[joint];
        float reach = vector.Length();
        if (reach < 0.01f)
        {
            return;
        }

        if (ClampHinge(vector / reach, upper, bends, roll, out Vector3 clamped))
        {
            Share(b, joint, end, (b.Pos[joint] + clamped * length - b.Pos[end]) * stiffness);
        }
    }

    private static bool ClampHinge(Vector3 lower, Vector3 upper, Vector3 bends, float roll, out Vector3 clamped)
    {
        clamped = lower;
        Vector3 across = upper.Cross(bends);
        float along = lower.Dot(upper);
        float bend = lower.Dot(bends);
        float side = lower.Dot(across);
        float newAlong = MathF.Max(along, -0.72f);
        float newBend = MathF.Max(bend, -0.04f);
        float most = 0.06f + roll * MathF.Max(0f, newBend);
        float newSide = Mathf.Clamp(side, -most, most);
        if (newAlong == along && newBend == bend && newSide == side)
        {
            return false;
        }

        clamped = SafeNorm(upper * newAlong + bends * newBend + across * newSide, upper);
        return true;
    }

    /// <summary>
    /// The iterations trade joints against turf and other bodies, and can stop short of either. What is drawn may not:
    /// this puts every limb exactly inside its range, moving only what hangs from the joint and adding no speed.
    /// </summary>
    private static void SettleLimbs(Body b)
    {
        Vector3 center = b.Center();
        Basis pelvis = PartFrame(b.Pos, Pelvis, Spine, HipL, HipR);
        Basis ribs = PartFrame(b.Pos, Spine, Chest, ShoulderL, ShoulderR);
        Settle(HipL, KneeL, AnkleL, ToeL, AnatomicalJointLimits.ThighL, pelvis * AnatomicalJointLimits.ThighRestL, -1f, 0.60f, b.Thigh, b.Shin);
        Settle(HipR, KneeR, AnkleR, ToeR, AnatomicalJointLimits.ThighR, pelvis * AnatomicalJointLimits.ThighRestR, -1f, 0.60f, b.Thigh, b.Shin);
        Settle(ShoulderL, ElbowL, WristL, -1, AnatomicalJointLimits.ArmL, ribs * AnatomicalJointLimits.ArmRestL, 1f, 4.5f, b.UpperArm, b.Forearm);
        Settle(ShoulderR, ElbowR, WristR, -1, AnatomicalJointLimits.ArmR, ribs * AnatomicalJointLimits.ArmRestR, 1f, 4.5f, b.UpperArm, b.Forearm);

        // Drawing up a leg does not lift him: the rest of him gives way by as much.
        Vector3 moved = b.Center() - center;
        for (int k = 0; k < Count; k++)
        {
            Shift(k, -moved);
        }

        // A limb that only fits below the turf holds the body up off it instead: he is lying on his own leg.
        float buried = 0f;
        for (int k = 0; k < Count; k++)
        {
            buried = MathF.Max(buried, b.Radii[k] - b.Pos[k].Y);
        }

        if (buried > 0.004f)
        {
            Vector3 raise = Vector3.Up * MathF.Min(0.45f * buried, 0.03f);
            for (int k = 0; k < Count; k++)
            {
                b.Pos[k] += raise;
                b.Prev[k] += raise;
            }
        }

        void Settle(int root, int joint, int end, int toe, in JointLimit limit, Basis rest, float bendSign,
            float roll, float upperLength, float lowerLength)
        {
            Vector3 upper = SafeNorm(b.Pos[joint] - b.Pos[root], rest.Y);
            Vector3 lower = SafeNorm(b.Pos[end] - b.Pos[joint], upper);
            bool swung = AnatomicalJointLimits.ClampDirection(limit, rest, upper, out Vector3 within);
            Vector3 bends = AnatomicalJointLimits.Carry(rest.Y, within, -rest.Z) * bendSign;
            bool bent = ClampHinge(lower, within, bends, roll, out Vector3 folded);
            if (!swung && !bent)
            {
                return;
            }

            Vector3 middle = b.Pos[root] + within * upperLength;
            Vector3 tip = middle + folded * lowerLength;
            if (toe >= 0)
            {
                Shift(toe, tip - b.Pos[end]);
            }

            Shift(joint, middle - b.Pos[joint]);
            Shift(end, tip - b.Pos[end]);
        }

        void Shift(int k, Vector3 by)
        {
            b.Pos[k] += by;
            b.Prev[k] += by;
        }
    }

    private static void EnforceCone(Body b, int parent, int child, Vector3 axis, float maxRadians, float stiffness)
    {
        Vector3 vector = b.Pos[child] - b.Pos[parent];
        float length = vector.Length();
        if (length < 0.001f)
        {
            return;
        }

        Vector3 direction = vector / length;
        float cosine = Mathf.Clamp(direction.Dot(axis), -1f, 1f);
        float limit = Mathf.Cos(maxRadians);
        if (cosine >= limit)
        {
            return;
        }

        Vector3 across = direction - axis * cosine;
        if (across.LengthSquared() < 1e-6f)
        {
            across = axis.Cross(Vector3.Up);
            if (across.LengthSquared() < 1e-6f)
            {
                across = axis.Cross(Vector3.Right);
            }
        }

        Vector3 clamped = (axis * limit + across.Normalized() * Mathf.Sin(maxRadians)).Normalized();
        Share(b, parent, child, (b.Pos[parent] + clamped * length - b.Pos[child]) * stiffness);
    }

    /// <summary>
    /// Moves a child landmark by a correction and its parent against it, by mass. A joint found far outside its range
    /// is walked back over a few frames; near the far side of the range "back" has no single direction to snap in.
    /// </summary>
    private static void Share(Body b, int parent, int child, Vector3 correction)
    {
        correction = correction.LimitLength(0.018f);
        float wp = b.InvMass[parent];
        float wc = b.InvMass[child];
        b.Pos[child] += correction * (wc / (wp + wc));
        b.Pos[parent] -= correction * (wp / (wp + wc));
    }

    private static void SolveSelfCollisions(Body b)
    {
        ClampDist(b, KneeL, KneeR, 0.17f, float.PositiveInfinity, 0.7f);
        ClampDist(b, AnkleL, AnkleR, 0.14f, float.PositiveInfinity, 0.7f);
        PushOutside(b, WristL, Pelvis, Chest, 0.20f);
        PushOutside(b, WristR, Pelvis, Chest, 0.20f);
        PushOutside(b, ElbowL, Pelvis, Chest, 0.21f);
        PushOutside(b, ElbowR, Pelvis, Chest, 0.21f);
        PushOutside(b, WristL, Chest, Head, 0.19f);
        PushOutside(b, WristR, Chest, Head, 0.19f);
    }

    private void SolveBallTuck(Body b)
    {
        int wrist = _leftTuck ? WristL : WristR;
        Vector3 sternum = b.Pos[Spine].Lerp(b.Pos[Chest], 0.35f);
        Vector3 out_ = b.Pos[wrist] - sternum;
        float distance = out_.Length();
        float limit = 0.36f * b.Scale;
        if (distance <= limit)
        {
            return;
        }

        float ww = b.InvMass[wrist];
        float wt = b.InvMass[Spine];
        Vector3 back = out_ / distance * ((distance - limit) * 0.55f / (ww + wt));
        b.Pos[wrist] -= back * ww;
        b.Pos[Spine] += back * wt;
    }

    // ---------------------------------------------------------------- bodies against bodies

    private static float TrunkGap(Body a, Body b)
    {
        float gap = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 7; j++)
            {
                (int a0, int a1, float ra) = Capsules[i];
                (int b0, int b1, float rb) = Capsules[j];
                gap = MathF.Min(gap, SegmentSegmentDistance(a.Pos[a0], a.Pos[a1], b.Pos[b0], b.Pos[b1], out _, out _) - ra - rb);
            }
        }

        return gap;
    }

    private static void ResolvePair(Body a, Body b, int capsules)
    {
        float apart = 1.3f * (a.Scale + b.Scale);
        if (a.Pos[Pelvis].DistanceSquaredTo(b.Pos[Pelvis]) > apart * apart)
        {
            return;
        }

        Vector3 between = SafeNorm(a.Pos[Spine] - b.Pos[Spine] + (a.Pos[Pelvis] - b.Pos[Pelvis]), Vector3.Up);
        for (int i = 0; i < capsules; i++)
        {
            (int a0, int a1, float ra) = Capsules[i];
            Vector3 p0 = a.Pos[a0];
            Vector3 p1 = a.Pos[a1];
            Vector3 low = p0.Min(p1);
            Vector3 high = p0.Max(p1);
            for (int j = 0; j < capsules; j++)
            {
                if (i >= FirstArmCapsule && j >= FirstArmCapsule)
                {
                    continue;
                }

                (int b0, int b1, float rb) = Capsules[j];
                float reach = ra + rb;
                Vector3 q0 = b.Pos[b0];
                Vector3 q1 = b.Pos[b1];
                if (MathF.Min(q0.X, q1.X) > high.X + reach || MathF.Max(q0.X, q1.X) < low.X - reach ||
                    MathF.Min(q0.Z, q1.Z) > high.Z + reach || MathF.Max(q0.Z, q1.Z) < low.Z - reach ||
                    MathF.Min(q0.Y, q1.Y) > high.Y + reach || MathF.Max(q0.Y, q1.Y) < low.Y - reach)
                {
                    continue;
                }

                float distance = SegmentSegmentDistance(p0, p1, q0, q1, out float s, out float t);
                if (distance >= reach)
                {
                    continue;
                }

                Vector3 normal = distance > 1e-5f ? (p0.Lerp(p1, s) - q0.Lerp(q1, t)) / distance : between;
                bool trunks = i < TrunkCapsules && j < TrunkCapsules;
                if (trunks && distance < reach * 0.4f)
                {
                    // Two center lines nearly touching say little about which way is out; the bodies' own sides do.
                    normal = SafeNorm(normal * (distance / (reach * 0.4f)) + between, between);
                }

                float wa0 = a.InvMass[a0] * (1f - s);
                float wa1 = a.InvMass[a1] * s;
                float wb0 = b.InvMass[b0] * (1f - t);
                float wb1 = b.InvMass[b1] * t;
                float denominator = wa0 * (1f - s) + wa1 * s + wb0 * (1f - t) + wb1 * t;
                if (denominator < 1e-8f)
                {
                    continue;
                }

                // Pads give: most of an overlap is taken out as position, a little as speed, so bodies never explode apart.
                Vector3 push = normal * ((trunks ? 0.6f : 0.45f) * MathF.Min(reach - distance, trunks ? 0.03f : 0.05f) / denominator);
                float quiet = trunks ? 0.86f : 0.72f;
                Move(a, a0, push * wa0, quiet);
                Move(a, a1, push * wa1, quiet);
                Move(b, b0, -push * wb0, quiet);
                Move(b, b1, -push * wb1, quiet);
                p0 = a.Pos[a0];
                p1 = a.Pos[a1];

                static void Move(Body body, int k, Vector3 by, float quiet)
                {
                    body.Pos[k] += by;
                    body.Prev[k] += by * quiet;
                }
            }
        }
    }

    /// <summary>
    /// Nobody stays lying across another man: once the fall is spent the pile comes undone sideways, so everyone has
    /// turf of his own to get up from. What one body gains the other gives, by mass.
    /// </summary>
    private void RollApart(float h)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            for (int j = i + 1; j < _bodies.Count; j++)
            {
                Body upper = _bodies[i], lower = _bodies[j];
                if (upper.Pos[Spine].Y < lower.Pos[Spine].Y)
                {
                    (upper, lower) = (lower, upper);
                }

                if (lower.Pos[Pelvis].Y > 0.55f * lower.Scale)
                {
                    continue;
                }

                Vector3 apart = TackleSelection.Flat(upper.Pos[Pelvis] + upper.Pos[Chest] - lower.Pos[Pelvis] - lower.Pos[Chest]) * 0.5f;
                Vector3 along = SafeNorm(TackleSelection.Flat(lower.Pos[Chest] - lower.Pos[Pelvis]), lower.Forward);
                Vector3 aside = Vector3.Up.Cross(along);
                float offset = apart.Dot(aside);
                float want = _tuning.PileSpacingMeters * 0.5f * (upper.Scale + lower.Scale);
                float reach = MathF.Abs(apart.Dot(along));
                if (MathF.Abs(offset) >= want || reach > 0.9f)
                {
                    continue;
                }

                float strength = _tuning.PileRollAcceleration * (1f - MathF.Abs(offset) / want) * Mathf.Clamp((_fallAge - 0.34f) / 0.2f, 0f, 1f);
                Vector3 push = aside * ((offset >= 0f ? 1f : -1f) * strength * h);
                float share = lower.TotalMass / (upper.TotalMass + lower.TotalMass);
                for (int k = 0; k < Count; k++)
                {
                    upper.Vel[k] += push * share;
                    lower.Vel[k] -= push * (1f - share);
                }
            }
        }
    }

    /// <summary>A man getting up shoves whoever is still lying against him out from under his feet.</summary>
    private void MakeRoom(Vector3 stand)
    {
        const float room = 0.58f;
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            Vector3 low = TackleSelection.Flat(body.Pos[Pelvis]);
            Vector3 spine = TackleSelection.Flat(body.Pos[Chest]) - low;
            float t = Mathf.Clamp((stand - low).Dot(spine) / MathF.Max(1e-4f, spine.LengthSquared()), 0f, 1f);
            Vector3 away = low + spine * t - stand;
            float distance = away.Length();
            if (distance >= room)
            {
                continue;
            }

            away = distance > 0.02f ? away / distance : body.Forward;
            float pace = 1.6f * (1f - distance / room);
            for (int k = 0; k < Count; k++)
            {
                body.Vel[k] += away * MathF.Max(0f, pace - body.Vel[k].Dot(away));
            }
        }
    }

    private static void PushOutside(Body b, int point, int from, int to, float distance)
    {
        Vector3 segment = b.Pos[to] - b.Pos[from];
        float length = segment.LengthSquared();
        float t = length > 1e-6f ? Mathf.Clamp((b.Pos[point] - b.Pos[from]).Dot(segment) / length, 0f, 1f) : 0f;
        Vector3 away = b.Pos[point] - (b.Pos[from] + segment * t);
        float gap = away.Length();
        if (gap >= distance || gap < 1e-5f)
        {
            return;
        }

        float wp = b.InvMass[point];
        float wa = b.InvMass[from] * (1f - t);
        float wb = b.InvMass[to] * t;
        Vector3 push = away / gap * (0.65f * (distance - gap) / (wp + wa * (1f - t) + wb * t));
        b.Pos[point] += push * wp;
        b.Pos[from] -= push * wa;
        b.Pos[to] -= push * wb;
    }

    private static void Dist(Body b, int i, int j, float rest, float stiffness)
    {
        Vector3 d = b.Pos[j] - b.Pos[i];
        float length = d.Length();
        if (length < 1e-6f)
        {
            return;
        }

        float w1 = b.InvMass[i];
        float w2 = b.InvMass[j];
        Vector3 correction = d * ((length - rest) * stiffness / (length * (w1 + w2)));
        b.Pos[i] += correction * w1;
        b.Pos[j] -= correction * w2;
    }

    private static void ClampDist(Body b, int i, int j, float minimum, float maximum, float stiffness)
    {
        float length = b.Pos[i].DistanceTo(b.Pos[j]);
        if (length < minimum || length > maximum)
        {
            Dist(b, i, j, length < minimum ? minimum : maximum, stiffness);
        }
    }

    private static Basis PartFrame(Vector3[] points, int low, int high, int leftSide, int rightSide)
    {
        Vector3 up = SafeNorm(points[high] - points[low], Vector3.Up);
        Vector3 left = points[leftSide] - points[rightSide];
        left = SafeNorm(left - up * left.Dot(up), Vector3.Right);
        return new Basis(left, up, left.Cross(up));
    }

    private static Basis TrunkFrame(Vector3[] points)
    {
        Vector3 up = SafeNorm(points[Chest] - points[Pelvis], Vector3.Up);
        Vector3 left = points[ShoulderL] - points[ShoulderR] + (points[HipL] - points[HipR]) * 1.4f;
        left = SafeNorm(left - up * left.Dot(up), Vector3.Right);
        return new Basis(left, up, left.Cross(up));
    }

    /// <summary>Exact closest distance between two segments.</summary>
    private static float SegmentSegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out float s, out float t)
    {
        Vector3 d1 = q1 - p1;
        Vector3 d2 = q2 - p2;
        Vector3 r = p1 - p2;
        float a = d1.Dot(d1);
        float e = d2.Dot(d2);
        float f = d2.Dot(r);
        if (a <= 1e-6f && e <= 1e-6f)
        {
            s = t = 0f;
            return r.Length();
        }

        if (a <= 1e-6f)
        {
            s = 0f;
            t = Mathf.Clamp(f / e, 0f, 1f);
        }
        else
        {
            float c = d1.Dot(r);
            if (e <= 1e-6f)
            {
                t = 0f;
                s = Mathf.Clamp(-c / a, 0f, 1f);
            }
            else
            {
                float b = d1.Dot(d2);
                float denominator = a * e - b * b;
                s = denominator > 1e-9f ? Mathf.Clamp((b * f - c * e) / denominator, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0f)
                {
                    t = 0f;
                    s = Mathf.Clamp(-c / a, 0f, 1f);
                }
                else if (t > 1f)
                {
                    t = 1f;
                    s = Mathf.Clamp((b - c) / a, 0f, 1f);
                }
            }
        }

        return (p1 + d1 * s).DistanceTo(p2 + d2 * t);
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        float length = v.LengthSquared();
        return length > 1e-8f && float.IsFinite(length) ? v / Mathf.Sqrt(length) : fallback;
    }

    /// <summary>One hand on the carrier. It aims at a moving point, holds with some give, and slips when overloaded.</summary>
    private struct Grip
    {
        public Vector3 Goal;
        public Vector3 Offset;
        public Vector3 Velocity;
        public float Aim;
        public bool Held;
    }

    private struct Plant
    {
        public bool Down;
        public Vector3 Anchor;
        public Vector3 Offset;
        public float Step;
    }

    private sealed class Body
    {
        public readonly ContactActor Actor;
        public readonly bool Carrier;
        public readonly float Mass;
        public readonly float Strength;
        public readonly float Scale;
        public readonly float TotalMass;
        public readonly Vector3[] Pos = new Vector3[Count];
        public readonly Vector3[] Prev = new Vector3[Count];
        public readonly Vector3[] Vel = new Vector3[Count];
        public readonly Vector3[] Target = new Vector3[Count];
        public readonly Vector3[] TargetFrom = new Vector3[Count];
        public readonly Vector3[] TargetVelocity = new Vector3[Count];
        public readonly float[] InvMass = new float[Count];
        public readonly float[] Radii = new float[Count];
        public readonly float[] Follow = new float[Regions];
        public readonly float[] Hold = [1f, 1f, 1f, 1f, 1f];
        private readonly Vector3[] _clip = new Vector3[Count];
        private readonly Vector3 _start;
        private Plant _left;
        private Plant _right;
        private Vector3 _warp;
        private bool _placed;
        private float _strikeClock;

        public readonly float PelvisToHip, HipWidth, ChestToShoulder, ShoulderWidth, WaistLength, RibLength, SpineToShoulder,
            SpineToHip, SideSpine, CrossSpine, HeadLength, Thigh, Shin, Foot, UpperArm, Forearm;

        public TacklePlan Plan;
        public AssistRole? Assist;
        public Grip Left;
        public Grip Right;
        public Vector3 Root;
        public Vector3 RootVelocity;
        public float Yaw;
        public float Tone;
        public float Settle;
        public bool Touched;
        public Vector3 Bearing;
        public float ContactAge;
        public float ApproachAge;
        public float StrikeImpact;
        public float StrikeEta;
        public float GroundedAt = -1f;
        public float Rested;
        public int Landed;
        public Vector3 LastForward;

        public Body(ContactActor actor, in TackleAthlete athlete, Body? target)
        {
            bool carrier = target is null;
            Actor = actor;
            Carrier = carrier;
            Mass = athlete.Mass;
            Strength = athlete.Strength;
            Scale = actor.Height / 1.85f;
            RootVelocity = TackleSelection.Flat(athlete.Velocity);
            Root = TackleSelection.Flat(actor.Root.GlobalPosition);
            Yaw = actor.Root.GlobalRotation.Y;
            // The pose as it was last drawn, moving the way it was last moving.
            LastForward = actor.CaptureTackleStart(Pos, Vel, RootVelocity);
            float scale = athlete.Mass / 98f;
            for (int k = 0; k < Count; k++)
            {
                InvMass[k] = 1f / (BaseMass[k] * scale);
                TotalMass += BaseMass[k] * scale;
                Radii[k] = LandmarkRadii[k] * Scale;
                Prev[k] = TargetFrom[k] = Target[k] = Pos[k];
            }

            Bearing = target is null ? Vector3.Zero : SafeNorm(Root - target.Root, -Forward);
            _start = TackleSelection.Flat(Pos[Pelvis]);
            float Pair(int a, int b, int c, int d) => (Pos[a].DistanceTo(Pos[b]) + Pos[c].DistanceTo(Pos[d])) * 0.5f;
            PelvisToHip = MathF.Max(0.08f, Pair(Pelvis, HipL, Pelvis, HipR));
            HipWidth = MathF.Max(0.16f, Pos[HipL].DistanceTo(Pos[HipR]));
            ChestToShoulder = MathF.Max(0.14f, Pair(Chest, ShoulderL, Chest, ShoulderR));
            ShoulderWidth = MathF.Max(0.30f, Pos[ShoulderL].DistanceTo(Pos[ShoulderR]));
            WaistLength = MathF.Max(0.10f, Pos[Pelvis].DistanceTo(Pos[Spine]));
            RibLength = MathF.Max(0.20f, Pos[Spine].DistanceTo(Pos[Chest]));
            SpineToShoulder = MathF.Max(0.22f, Pair(Spine, ShoulderL, Spine, ShoulderR));
            SpineToHip = MathF.Max(0.12f, Pair(Spine, HipL, Spine, HipR));
            SideSpine = MathF.Max(0.36f, Pair(HipL, ShoulderL, HipR, ShoulderR));
            CrossSpine = MathF.Max(0.42f, Pair(HipL, ShoulderR, HipR, ShoulderL));
            HeadLength = MathF.Max(0.16f, Pos[Chest].DistanceTo(Pos[Head]));
            Thigh = MathF.Max(0.32f, Pair(HipL, KneeL, HipR, KneeR));
            Shin = MathF.Max(0.32f, Pair(KneeL, AnkleL, KneeR, AnkleR));
            Foot = MathF.Max(0.14f, Pair(AnkleL, ToeL, AnkleR, ToeR));
            UpperArm = MathF.Max(0.22f, Pair(ShoulderL, ElbowL, ShoulderR, ElbowR));
            Forearm = MathF.Max(0.20f, Pair(ElbowL, WristL, ElbowR, WristR));
        }

        public Vector3 Forward => new(Mathf.Sin(Yaw), 0f, Mathf.Cos(Yaw));
        public Vector3 Travel => TackleSelection.Flat(Pos[Pelvis]) - _start;
        public (Vector3? Left, Vector3? Right) PlantedFeet =>
            (_left.Down ? _left.Anchor : null, _right.Down ? _right.Anchor : null);

        public void SetFollow(float pelvis, float torso, float head, float legs, float arms) =>
            (Follow[0], Follow[1], Follow[2], Follow[3], Follow[4]) = (pelvis, torso, head, legs, arms);

        public void SetHold(float pelvis, float torso, float head, float legs, float arms) =>
            (Hold[0], Hold[1], Hold[2], Hold[3], Hold[4]) = (pelvis, torso, head, legs, arms);

        /// <summary>While play is live the root is the committed one, plus the offset that closes the tackler on.</summary>
        public void RideRoot(float dt, bool live)
        {
            if (!live)
            {
                return;
            }

            Vector3 root = TackleSelection.Flat(Actor.Root.GlobalPosition) + _warp;
            Vector3 velocity = ((root - Root) / dt).LimitLength(12f);
            RootVelocity = RootVelocity.Lerp(velocity, 1f - Mathf.Exp(-20f * dt));
            Root = root;
            if (Carrier)
            {
                Yaw = Actor.Root.GlobalRotation.Y;
            }
        }

        /// <summary>Bounded motion warping: a visual nudge spread over the approach, never past what a lunge covers.</summary>
        public void WarpToward(Vector3 spot, float step, float limit)
        {
            Vector3 committed = TackleSelection.Flat(Actor.Root.GlobalPosition);
            Vector3 want = TackleSelection.Flat(spot - committed).LimitLength(limit);
            Vector3 before = _warp;
            _warp = _warp.MoveToward(want, step);
            Root += _warp - before;
        }

        /// <summary>Stretches or squeezes the strike so its contact marker lands when the bodies do.</summary>
        public void TimeStrike(float eta)
        {
            StrikeEta = eta;
            float left = StrikeImpact - _strikeClock;
            Actor.SetTackleClipSpeed(left > 0.01f ? Mathf.Clamp(left / MathF.Max(eta, 0.012f), 0.35f, 2.4f) : 0.35f);
        }

        public void EndStrikeTiming() => Actor.SetTackleClipSpeed(1f);

        /// <summary>After the strike's follow-through the tackler keeps his feet moving under the wrap.</summary>
        public void LoopWrap(float speed)
        {
            if (Plan.Family is not (TackleFamily.Dive or TackleFamily.Shoestring) && Actor.TackleClipFinished(0.12f))
            {
                Actor.PlayTackleClip(ContactAnimationPlan.HoldClip(Plan), 0f, 0.14f, Mathf.Clamp(speed / 2.2f, 0.7f, 1.5f),
                    ContactAnimationPlan.TackleWrap);
            }
        }

        public void SampleClip(float dt) => _strikeClock = Actor.SampleTackleClip(dt, _clip);

        /// <summary>Stands the clip pose on this body's own root and pins the feet that carry weight.</summary>
        public void PlaceTargets(float dt, bool plantFeet)
        {
            Transform3D stand = new Transform3D(new Basis(Vector3.Up, Yaw), Root) * Actor.Root.GlobalTransform.AffineInverse();
            for (int k = 0; k < Count; k++)
            {
                TargetFrom[k] = Target[k];
                Target[k] = stand * _clip[k];
            }

            float grip = plantFeet ? Hold[LegRegion] : 0f;
            PlantFoot(ref _left, AnkleL, ToeL, KneeL, grip, dt);
            PlantFoot(ref _right, AnkleR, ToeR, KneeR, grip, dt);
            for (int k = 0; k < Count; k++)
            {
                if (!_placed)
                {
                    TargetFrom[k] = Target[k];
                }

                // A clip change is a new goal, not a real speed; only motion a body could make is led.
                Vector3 velocity = (Target[k] - TargetFrom[k]) / dt;
                TargetVelocity[k] = _placed ? velocity.LimitLength(11f) : RootVelocity;
            }

            _placed = true;
        }

        private void PlantFoot(ref Plant plant, int ankle, int toe, int knee, float weight, float dt)
        {
            Vector3 foot = Target[ankle];
            float floor = Radii[ankle] + 0.035f * Scale;
            bool low = weight > 0.35f && foot.Y < floor + (plant.Down ? 0.035f : 0.012f);
            if (plant.Step > 0f)
            {
                // A foot dragged past its reach is picked up and set down again under the hips.
                plant.Step -= dt;
                plant.Offset *= Mathf.Exp(-22f * dt);
                float lift = Mathf.Sin(Mathf.Clamp(plant.Step / 0.13f, 0f, 1f) * Mathf.Pi) * 0.09f;
                Target[ankle] += plant.Offset + Vector3.Up * lift;
                Target[toe] += plant.Offset + Vector3.Up * lift;
                plant.Down = false;
                return;
            }

            if (low)
            {
                if (!plant.Down)
                {
                    plant.Down = true;
                    plant.Anchor = TackleSelection.Flat(foot + plant.Offset);
                }

                plant.Offset = TackleSelection.Flat(plant.Anchor - foot);
                if (plant.Offset.Length() > 0.24f * Scale)
                {
                    plant.Step = 0.13f;
                }
            }
            else
            {
                plant.Down = false;
                plant.Offset *= Mathf.Exp(-16f * dt);
            }

            Target[ankle] += plant.Offset;
            Target[toe] += plant.Offset;
            Target[knee] += plant.Offset * 0.5f;
        }

        public Vector3 Center()
        {
            Vector3 center = Vector3.Zero;
            for (int k = 0; k < Count; k++)
            {
                center += Pos[k] / InvMass[k];
            }

            return center / TotalMass;
        }

        /// <summary>Velocity of the center of mass.</summary>
        public Vector3 Drift()
        {
            Vector3 momentum = Vector3.Zero;
            for (int k = 0; k < Count; k++)
            {
                momentum += Vel[k] / InvMass[k];
            }

            return momentum / TotalMass;
        }

        /// <summary>Center of mass, its velocity, and the rigid spin the landmarks share.</summary>
        public void MeasureMotion(out Vector3 center, out Vector3 drift, out Vector3 spin, out Basis inverseInertia)
        {
            center = Vector3.Zero;
            drift = Vector3.Zero;
            for (int k = 0; k < Count; k++)
            {
                float m = 1f / InvMass[k];
                center += Pos[k] * m;
                drift += Vel[k] * m;
            }

            center /= TotalMass;
            drift /= TotalMass;
            Vector3 turning = Vector3.Zero;
            float xx = 0.4f, yy = 0.4f, zz = 0.4f, xy = 0f, xz = 0f, yz = 0f;
            for (int k = 0; k < Count; k++)
            {
                float m = 1f / InvMass[k];
                Vector3 r = Pos[k] - center;
                turning += r.Cross(Vel[k] - drift) * m;
                xx += m * (r.Y * r.Y + r.Z * r.Z);
                yy += m * (r.X * r.X + r.Z * r.Z);
                zz += m * (r.X * r.X + r.Y * r.Y);
                xy -= m * r.X * r.Y;
                xz -= m * r.X * r.Z;
                yz -= m * r.Y * r.Z;
            }

            inverseInertia = new Basis(new Vector3(xx, xy, xz), new Vector3(xy, yy, yz), new Vector3(xz, yz, zz)).Inverse();
            spin = inverseInertia * turning;
        }
    }
}

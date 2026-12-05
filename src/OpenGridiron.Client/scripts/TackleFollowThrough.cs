// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal enum TackleImpactKind
{
    FormWrap,
    ChaseDive,
    SideAngle,
    SoloFall
}

/// <summary>
/// Presentation-only 240 Hz active articulated multi-body XPBD tackle physics solver.
/// Simulates colliding 17-landmark humanoids with anatomical bone lengths, hinge/cone joint limits,
/// body-to-body capsule non-penetration, Euphoria-style active muscle reflexes (carrier ball tuck,
/// free-arm turf brace, tackler waist wrap & release, chin tuck), momentum carry-through, and turf
/// Coulomb friction/bounce. Never mutates authoritative simulation state or actor roots.
/// </summary>
internal sealed class TackleFollowThrough
{
    private const float Substep = 1f / 240f;
    private const int ConstraintIterations = 8;
    private const float Gravity = 9.81f;
    private const float MaxSimulationSeconds = 1.65f;

    // Landmark indices inside each ArticulatedBody.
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

    // Capsule definitions (start, end, radius in meters) for body-to-body collision.
    private static readonly (int A, int B, float Radius)[] BodyCapsules =
    [
        (Pelvis, Chest, 0.185f),       // Torso / ribcage (anatomical pad depth)
        (ShoulderL, ShoulderR, 0.145f),// Shoulder pads
        (HipL, HipR, 0.140f),          // Hip pads / pelvis width
        (Chest, Head, 0.142f),         // Helmet / head
        (HipL, KneeL, 0.105f),         // Left thigh
        (HipR, KneeR, 0.105f),         // Right thigh
        (KneeL, AnkleL, 0.082f),       // Left shin
        (KneeR, AnkleR, 0.082f),       // Right shin
        (ShoulderL, ElbowL, 0.078f),   // Left upper arm
        (ShoulderR, ElbowR, 0.078f)    // Right upper arm
    ];

    private readonly List<ArticulatedBody> _bodies = new(3);
    private readonly ArticulatedBody _runnerBody;
    private readonly ArticulatedBody? _primaryDefenderBody;
    private readonly TackleImpactKind _impactKind;
    private readonly bool _leftTuck;
    private readonly Vector3 _initialAxis;
    private readonly float _closingSpeed;
    private readonly Action<Vector3, Vector3>? _onTurfImpact;
    private float _accumulator;
    private float _age;
    private bool _settled;

    public TackleFollowThrough(
        ContactActor? defender,
        ContactActor runner,
        PlayerSnapshot? hitDefender,
        PlayerSnapshot hitRunner,
        PlayerSnapshot? incomingDefender,
        PlayerSnapshot incomingRunner,
        IReadOnlyList<(ContactActor Actor, PlayerSnapshot Hit, PlayerSnapshot Incoming)>? extraTacklers = null,
        Action<Vector3, Vector3>? onTurfImpact = null)
    {
        Defender = defender;
        Runner = runner;
        _onTurfImpact = onTurfImpact;

        Vector3 runnerVel = Ground(PracticeField.Point(incomingRunner.VelocityMetersPerSecond));
        Vector3 defenderVel = incomingDefender is not null
            ? Ground(PracticeField.Point(incomingDefender.VelocityMetersPerSecond))
            : Vector3.Zero;

        float runnerYaw = PracticeView.InterpolateYaw(hitRunner.HeadingRadians, hitRunner.HeadingRadians, 1f);
        var runnerBasis = new Basis(Vector3.Up, runnerYaw);
        Vector3 runnerForward = runnerVel.LengthSquared() > 0.36f ? runnerVel.Normalized() : runnerBasis.Z;

        Vector3 axis;
        if (defender is not null && hitDefender is not null)
        {
            Vector3 diff = Ground(PracticeField.Point(hitRunner.PositionMeters - hitDefender.PositionMeters));
            float gap = diff.Length();
            axis = gap > 0.01f ? diff / gap : runnerForward;
            float approachDot = (-axis).Dot(runnerForward);
            _impactKind = approachDot > 0.35f
                ? TackleImpactKind.FormWrap
                : approachDot < -0.35f
                    ? TackleImpactKind.ChaseDive
                    : TackleImpactKind.SideAngle;
            _closingSpeed = Mathf.Clamp((defenderVel - runnerVel).Dot(axis), 0f, 11f);
        }
        else
        {
            axis = runnerForward;
            _impactKind = TackleImpactKind.SoloFall;
            _closingSpeed = runnerVel.Length();
        }

        _initialAxis = axis;
        // Keep the football tucked in the carrier's established right carrying arm so it never teleports hands on contact.
        _leftTuck = false;

        _runnerBody = CreateBody(runner, hitRunner, runnerVel, isRunner: true, _leftTuck);
        _bodies.Add(_runnerBody);

        if (defender is not null && hitDefender is not null)
        {
            _primaryDefenderBody = CreateBody(defender, hitDefender, defenderVel, isRunner: false, leftTuck: false);
            _bodies.Add(_primaryDefenderBody);
        }

        if (extraTacklers is not null)
        {
            for (int i = 0; i < extraTacklers.Count; i++)
            {
                (ContactActor extraActor, PlayerSnapshot extraHit, PlayerSnapshot extraInc) = extraTacklers[i];
                if (extraActor == runner || extraActor == defender)
                {
                    continue;
                }

                Vector3 extraVel = Ground(PracticeField.Point(extraInc.VelocityMetersPerSecond));
                _bodies.Add(CreateBody(extraActor, extraHit, extraVel, isRunner: false, leftTuck: false));
            }
        }

        // Apply authentic initial impact momentum transfer & biomechanical torque before first step.
        ApplyInitialImpactImpulse(runnerVel, defenderVel, runnerForward, runnerBasis.X);

        // Cleanly separate any pre-existing overlap at t=0 and sync PrevPos so zero phantom velocity is injected.
        for (int pass = 0; pass < 6; pass++)
        {
            ResolveAllBodyCollisions(posOnly: true);
            for (int b = 0; b < _bodies.Count; b++)
            {
                SolveTorsoFrame(_bodies[b]);
                SolveBoneLengths(_bodies[b]);
                SolveGroundPlane(_bodies[b]);
            }
        }

        for (int b = 0; b < _bodies.Count; b++)
        {
            ArticulatedBody body = _bodies[b];
            for (int i = 0; i < TackleBodyPose.LandmarkCount; i++)
            {
                body.PrevPos[i] = body.Pos[i];
            }
        }

        // Sync initial frame onto all participating skeletons.
        PushPosesToActors();
    }

    public ContactActor? Defender { get; }
    public ContactActor Runner { get; }
    public TackleImpactKind ImpactKind => _impactKind;
    public float AgeSeconds => _age;
    public bool Gripping => _primaryDefenderBody is not null && _age < 0.56f;
    public Vector3 RunnerTravel => _runnerBody.HorizontalTravel;
    public Vector3 DefenderTravel => _primaryDefenderBody?.HorizontalTravel ?? Vector3.Zero;

    public bool Involves(ContactActor actor)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            if (_bodies[i].Actor == actor)
            {
                return true;
            }
        }

        return false;
    }

    public float MinimumBodyClearanceMeters()
    {
        if (_primaryDefenderBody is null)
        {
            return 1f;
        }

        float minGap = float.PositiveInfinity;
        // Check defender helmet/chest vs runner chest/pelvis/helmet clearance.
        int[] critical = [0, 1, 3];
        foreach (int i in critical)
        {
            (int a0, int a1, float rA) = BodyCapsules[i];
            foreach (int j in critical)
            {
                (int b0, int b1, float rB) = BodyCapsules[j];
                float dist = SegmentSegmentDistance(
                    _primaryDefenderBody.Pos[a0], _primaryDefenderBody.Pos[a1],
                    _runnerBody.Pos[b0], _runnerBody.Pos[b1], out _, out _);
                minGap = Mathf.Min(minGap, dist - (rA + rB));
            }
        }

        return minGap;
    }

    public void Advance(float seconds)
    {
        if (seconds <= 0f || _settled)
        {
            return;
        }

        _accumulator += Mathf.Min(seconds, 0.1f);
        while (_accumulator >= Substep)
        {
            _accumulator -= Substep;
            StepPhysics(Substep);
            if (_settled)
            {
                _accumulator = 0f;
                break;
            }
        }

        PushPosesToActors();
    }

    private static ArticulatedBody CreateBody(ContactActor actor, PlayerSnapshot snap, Vector3 incomingVel,
        bool isRunner, bool leftTuck)
    {
        TackleBodyPose live = actor.CaptureLiveRagdollPose();
        actor.StartPhysicsTackle(defender: !isRunner, leftTuck: leftTuck);
        float massScale = Mathf.Clamp((actor.Height * actor.CollisionRadius * actor.CollisionRadius) / (1.85f * 0.35f * 0.35f),
            0.78f, 1.48f);
        return new ArticulatedBody(actor, snap, live, incomingVel, massScale, isRunner);
    }

    private void ApplyInitialImpactImpulse(Vector3 runnerVel, Vector3 defenderVel, Vector3 runnerForward, Vector3 runnerLeft)
    {
        Vector3 hitDir = _initialAxis;
        float speedMag = Mathf.Max(_closingSpeed, (runnerVel - defenderVel).Length());
        float impulseStrength = Mathf.Clamp(speedMag * 0.45f + 2.2f, 2.2f, 6.8f);

        if (_primaryDefenderBody is null)
        {
            // Solo stumble / fall forward: legs slow while upper torso pitches forward.
            Vector3 fallDir = runnerVel.LengthSquared() > 0.25f ? runnerVel.Normalized() : runnerForward;
            AddVelocity(_runnerBody, [Chest, ShoulderL, ShoulderR, Head], fallDir * 1.4f + Vector3.Down * 1.2f);
            AddVelocity(_runnerBody, [KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR], -fallDir * 2.1f + Vector3.Up * 0.45f);
            return;
        }

        float mRun = _runnerBody.TotalMass;
        float mDef = _primaryDefenderBody.TotalMass;
        float runShare = mDef / (mRun + mDef);
        float defShare = mRun / (mRun + mDef);

        // Conserve linear momentum with realistic pad/cleat energy absorption (~16% inelastic loss on impact).
        Vector3 comVel = (runnerVel * mRun + defenderVel * mDef) / (mRun + mDef);
        Vector3 baseComVel = (comVel * 0.84f).LimitLength(6.4f);
        Vector3 sideNormal = Vector3.Up.Cross(hitDir).Normalized();
        if (sideNormal.LengthSquared() < 0.01f)
        {
            sideNormal = runnerLeft;
        }

        // Determine natural roll side from relative lateral velocity or slight anatomical asymmetry.
        float latDot = (defenderVel - runnerVel).Dot(sideNormal);
        float lateralSign = Mathf.Abs(latDot) > 0.15f ? (latDot >= 0f ? 1f : -1f) : (_leftTuck ? -1f : 1f);

        // Reset both bodies to realistic post-impact conserved momentum before applying rotational hit torques.
        SetBodyBaseVelocity(_runnerBody, baseComVel.Lerp(runnerVel * 0.84f, 0.35f).LimitLength(6.6f));
        SetBodyBaseVelocity(_primaryDefenderBody, baseComVel.Lerp(defenderVel * 0.78f, 0.25f).LimitLength(6.0f));

        switch (_impactKind)
        {
            case TackleImpactKind.ChaseDive:
                {
                    // Rear chase / dive tackle: defender drives into runner's hips & thighs from behind.
                    // Lower body decelerates on contact while upper torso pitches forward & sideways into an athletic sprawl!
                    Vector3 driveDir = baseComVel.LengthSquared() > 0.36f ? baseComVel.Normalized() : runnerForward;
                    float torqueScale = Mathf.Clamp(runnerVel.Length() * 0.22f + 0.80f, 0.95f, 2.35f);

                    AddVelocity(_runnerBody, [Chest, ShoulderL, ShoulderR, Head],
                        driveDir * (0.70f * torqueScale) + sideNormal * (lateralSign * 0.65f) + Vector3.Down * 1.55f);
                    AddVelocity(_runnerBody, [Pelvis, HipL, HipR],
                        driveDir * (0.20f * torqueScale) + sideNormal * (lateralSign * 0.35f) + Vector3.Down * 0.90f);
                    AddVelocity(_runnerBody, [KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR],
                        -driveDir * (1.20f * torqueScale) + Vector3.Up * 1.10f - sideNormal * (lateralSign * 0.25f));

                    // Defender launches into a low driving wrap right behind/beside the runner's hips & legs.
                    Vector3 defDiveDir = (driveDir - sideNormal * (lateralSign * 0.22f)).Normalized();
                    AddVelocity(_primaryDefenderBody, [Chest, ShoulderL, ShoulderR, Head, ElbowL, ElbowR, WristL, WristR],
                        defDiveDir * (0.65f * torqueScale) + Vector3.Down * 1.85f);
                    AddVelocity(_primaryDefenderBody, [Pelvis, HipL, HipR],
                        driveDir * (0.25f * torqueScale) - sideNormal * (lateralSign * 0.32f) + Vector3.Down * 1.25f);
                    AddVelocity(_primaryDefenderBody, [KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR],
                        -driveDir * (0.70f * torqueScale) + Vector3.Up * 0.80f);
                    break;
                }

            case TackleImpactKind.FormWrap:
                {
                    // Head-on form tackle / big hit: defender drops shoulder into carrier's midsection & drives THROUGH!
                    // Carrier's hips & torso drive back onto back/side while tackler rides forward over/beside them!
                    float driveForce = Mathf.Clamp(1.45f + _closingSpeed * 0.16f, 1.45f, 3.0f);
                    AddVelocity(_runnerBody, [Pelvis, HipL, HipR],
                        hitDir * (driveForce * (0.88f + runShare * 0.35f)) + sideNormal * (lateralSign * 0.35f) + Vector3.Up * 0.22f);
                    AddVelocity(_runnerBody, [Chest, ShoulderL, ShoulderR, Head],
                        hitDir * (driveForce * (1.08f + runShare * 0.40f)) + sideNormal * (lateralSign * 0.55f) + Vector3.Down * 0.95f);
                    AddVelocity(_runnerBody, [KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR],
                        -hitDir * (driveForce * 0.40f) + Vector3.Up * 1.35f);

                    // Defender stays square and drives shoulder straight through along hitDir, landing beside/over the runner!
                    AddVelocity(_primaryDefenderBody, [Chest, ShoulderL, ShoulderR, Head],
                        hitDir * (driveForce * (0.82f + defShare * 0.25f)) - sideNormal * (lateralSign * 0.24f) + Vector3.Down * 1.65f);
                    AddVelocity(_primaryDefenderBody, [Pelvis, HipL, HipR],
                        hitDir * (driveForce * 0.65f) - sideNormal * (lateralSign * 0.20f) + Vector3.Down * 1.15f);
                    AddVelocity(_primaryDefenderBody, [KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR],
                        -hitDir * 0.45f + Vector3.Up * 0.60f);
                    break;
                }

            case TackleImpactKind.SideAngle:
                {
                    // Side / sideline angle tackle: strong lateral impulse into near hip rolls runner onto far shoulder!
                    float sideForce = Mathf.Clamp(1.30f + _closingSpeed * 0.16f, 1.30f, 2.85f);
                    AddVelocity(_runnerBody, [Pelvis, HipL, HipR],
                        hitDir * (sideForce * 0.85f) + Vector3.Up * 0.22f);
                    AddVelocity(_runnerBody, [Chest, ShoulderL, ShoulderR, Head],
                        hitDir * (sideForce * 1.10f) + Vector3.Down * 1.05f);
                    AddVelocity(_runnerBody, [KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR],
                        -hitDir * (sideForce * 0.50f) + Vector3.Up * 1.15f);

                    AddVelocity(_primaryDefenderBody, [Chest, ShoulderL, ShoulderR, Head],
                        hitDir * (sideForce * 0.65f) + Vector3.Down * 1.75f);
                    AddVelocity(_primaryDefenderBody, [Pelvis, HipL, HipR],
                        hitDir * (sideForce * 0.50f) + Vector3.Down * 1.25f);
                    AddVelocity(_primaryDefenderBody, [KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR],
                        -hitDir * 0.40f + Vector3.Up * 0.60f);
                    break;
                }
        }

        // Extra assisting tacklers dive/pile into the carrier's hips from their own approach angle.
        for (int i = 0; i < _bodies.Count; i++)
        {
            ArticulatedBody extra = _bodies[i];
            if (extra == _runnerBody || extra == _primaryDefenderBody)
            {
                continue;
            }

            Vector3 toRunner = Ground(_runnerBody.Pos[Pelvis] - extra.Pos[Pelvis]);
            Vector3 dir = toRunner.LengthSquared() > 0.01f ? toRunner.Normalized() : hitDir;
            AddVelocity(extra, [Chest, ShoulderL, ShoulderR, Head], dir * 2.4f + Vector3.Down * 1.7f);
            AddVelocity(extra, [Pelvis, HipL, HipR], dir * 1.8f + Vector3.Down * 1.1f);
        }
    }

    private static void SetBodyBaseVelocity(ArticulatedBody body, Vector3 vel)
    {
        for (int i = 0; i < TackleBodyPose.LandmarkCount; i++)
        {
            body.Vel[i] = vel;
        }
    }

    private static void AddVelocity(ArticulatedBody body, ReadOnlySpan<int> indices, Vector3 dv)
    {
        for (int i = 0; i < indices.Length; i++)
        {
            body.Vel[indices[i]] += dv;
        }
    }

    private void StepPhysics(float dt)
    {
        _age += dt;
        if (_age >= MaxSimulationSeconds)
        {
            _settled = true;
            return;
        }

        // 1. Symplectic velocity prediction + gravity + mild air drag.
        float airDrag = Mathf.Exp(-0.45f * dt);
        for (int b = 0; b < _bodies.Count; b++)
        {
            ArticulatedBody body = _bodies[b];
            for (int i = 0; i < TackleBodyPose.LandmarkCount; i++)
            {
                body.PrevPos[i] = body.Pos[i];
                body.Vel[i] = body.Vel[i] * airDrag;
                body.Vel[i].Y -= Gravity * dt;
                body.Pos[i] += body.Vel[i] * dt;
            }
        }

        // 2. Apply Euphoria-style active muscle reflexes (ball tuck, turf brace, tackler waist wrap, chin tuck).
        ApplyActiveMuscleReflexes(dt);

        // 3. Iterative XPBD internal skeleton & ground constraint projection.
        for (int iter = 0; iter < ConstraintIterations; iter++)
        {
            for (int b = 0; b < _bodies.Count; b++)
            {
                ArticulatedBody body = _bodies[b];
                SolveTorsoFrame(body);
                SolveBoneLengths(body);
                SolveAnatomicalJointLimits(body);
                SolveSelfCollisions(body);
                if (body.IsRunner)
                {
                    SolveCarrierBallTuckLeash(body, _leftTuck);
                }

                SolveGroundPlane(body);
            }

            if (_primaryDefenderBody is not null)
            {
                SolveTacklerWrapGrip(_primaryDefenderBody, _runnerBody);
            }

            // Split-impulse body-body separation: separates penetrating capsules WITHOUT creating upward catapult velocities!
            ResolveAllBodyCollisions(posOnly: false);
        }

        // 4. Derive post-constraint velocities + apply realistic Coulomb turf friction & subtle pad bounce.
        float maxSpeedSq = 0f;
        float invDt = 1f / dt;
        for (int b = 0; b < _bodies.Count; b++)
        {
            ArticulatedBody body = _bodies[b];
            for (int i = 0; i < TackleBodyPose.LandmarkCount; i++)
            {
                Vector3 preVel = body.Vel[i];
                Vector3 newVel = (body.Pos[i] - body.PrevPos[i]) * invDt;

                // Prevent any constraint solver spike from launching a player upward into the air!
                if (newVel.Y > preVel.Y + 0.85f)
                {
                    newVel.Y = preVel.Y + 0.85f;
                }

                if (newVel.Y > 1.45f)
                {
                    newVel.Y = 1.45f;
                }

                // Clamp total particle speed to realistic athletic tackle range (<= 9.5 m/s).
                float speedSq = newVel.LengthSquared();
                if (speedSq > 90.25f)
                {
                    newVel *= 9.5f / Mathf.Sqrt(speedSq);
                }

                float radius = body.Radii[i];
                bool onGround = body.Pos[i].Y <= radius + 0.012f;
                if (onGround)
                {
                    // Emit subtle turf crumb spray on heavy torso/hip/knee ground impact.
                    if (_onTurfImpact is not null && !body.ImpactedTurf &&
                        i is Pelvis or Chest or ShoulderL or ShoulderR or HipL or HipR &&
                        (preVel.Y < -1.8f || new Vector2(newVel.X, newVel.Z).LengthSquared() > 5.5f))
                    {
                        body.ImpactedTurf = true;
                        _onTurfImpact(new Vector3(body.Pos[i].X, 0.04f, body.Pos[i].Z), new Vector3(newVel.X, 0f, newVel.Z));
                    }

                    // Subtle cushioned pad bounce on heavy impact, zero chatter at low speed.
                    if (preVel.Y < -1.6f && newVel.Y <= 0.05f)
                    {
                        newVel.Y = Mathf.Min(-preVel.Y * 0.10f, 0.55f);
                    }
                    else if (newVel.Y < 0f)
                    {
                        newVel.Y = 0f;
                    }

                    // Coulomb turf skid friction: authentic 1.5-3.0 m slide from sprint, then crisp halt on field turf.
                    Vector3 horiz = new(newVel.X, 0f, newVel.Z);
                    float hSpeed = horiz.Length();
                    if (hSpeed > 0.001f)
                    {
                        float mu = hSpeed < 1.3f || _age > 0.78f ? 1.38f : 0.82f;
                        // Cleat bite in the first 0.12s while feet are still planting.
                        if ((i == AnkleL || i == AnkleR || i == ToeL || i == ToeR) && _age < 0.12f)
                        {
                            mu = 1.25f;
                        }

                        float frictionDecel = mu * Gravity * dt;
                        float nextSpeed = Mathf.Max(0f, hSpeed - frictionDecel);
                        float scale = nextSpeed / hSpeed;
                        newVel.X *= scale;
                        newVel.Z *= scale;
                    }
                }

                // Gentle internal joint damping to dissipate residual high-frequency vibration after 0.65s.
                if (_age > 0.65f)
                {
                    float settleDamp = Mathf.Exp(-3.2f * Mathf.Clamp((_age - 0.65f) * 1.4f, 0f, 1f) * dt);
                    newVel *= settleDamp;
                }

                body.Vel[i] = newVel;
                maxSpeedSq = Mathf.Max(maxSpeedSq, newVel.LengthSquared());
            }
        }

        if (_age > 0.95f && maxSpeedSq < 0.006f)
        {
            _settled = true;
        }
    }

    private void ApplyActiveMuscleReflexes(float dt)
    {
        // --- 1. CARRIER REFLEXES ---
        GetChestFrame(_runnerBody, out Vector3 rNeck, out Vector3 rLeft, out Vector3 rUp, out Vector3 rFwd);
        // True mid-ribcage sternum (Pos[Chest] is neck base ~1.57m; sternum is halfway down to pelvis ~1.27m!).
        Vector3 rSternum = _runnerBody.Pos[Pelvis].Lerp(rNeck, 0.52f);

        // (a) Ball-carrying arm stays tucked high-and-tight against the carrier's ribcage through the ENTIRE fall & roll!
        int carryElbow = _leftTuck ? ElbowL : ElbowR;
        int carryWrist = _leftTuck ? WristL : WristR;
        int freeElbow = _leftTuck ? ElbowR : ElbowL;
        int freeWrist = _leftTuck ? WristR : WristL;
        float carrySign = _leftTuck ? 1f : -1f;

        Vector3 tuckWristGoal = rSternum + rLeft * (carrySign * 0.16f) + rFwd * 0.27f - rUp * 0.04f;
        Vector3 tuckElbowGoal = rSternum + rLeft * (carrySign * 0.33f) - rUp * 0.12f - rFwd * 0.02f;
        PullParticle(_runnerBody, carryWrist, tuckWristGoal, stiffness: 64f, dt);
        PullParticle(_runnerBody, carryElbow, tuckElbowGoal, stiffness: 42f, dt);

        // (b) Free arm braces toward turf while falling, then bends naturally near chest/hip (NEVER limp T-pose!).
        float carrierChestY = rSternum.Y;
        if (carrierChestY > 0.36f && _age < 0.65f)
        {
            Vector3 fallVel = _runnerBody.Vel[Chest];
            Vector3 horizFall = new Vector3(fallVel.X, 0f, fallVel.Z).LimitLength(2.5f) * 0.08f;
            Vector3 braceWristGoal = rSternum - rLeft * (carrySign * 0.32f) + rFwd * 0.24f + horizFall + Vector3.Down * 0.30f;
            braceWristGoal.Y = Mathf.Max(0.08f, braceWristGoal.Y);
            PullParticle(_runnerBody, freeWrist, braceWristGoal, stiffness: 24f, dt);
            Vector3 braceElbowGoal = rSternum - rLeft * (carrySign * 0.34f) + Vector3.Down * 0.08f;
            PullParticle(_runnerBody, freeElbow, braceElbowGoal, stiffness: 16f, dt);
        }
        else
        {
            // Grounded athletic guard: free arm bent comfortably in front of stomach/chest protecting ball & ribs.
            Vector3 guardWrist = rSternum - rLeft * (carrySign * 0.14f) + rFwd * 0.28f - rUp * 0.08f;
            Vector3 guardElbow = rSternum - rLeft * (carrySign * 0.34f) + rFwd * 0.06f - rUp * 0.08f;
            guardWrist.Y = Mathf.Max(0.08f, guardWrist.Y);
            guardElbow.Y = Mathf.Max(0.09f, guardElbow.Y);
            PullParticle(_runnerBody, freeWrist, guardWrist, stiffness: 22f, dt);
            PullParticle(_runnerBody, freeElbow, guardElbow, stiffness: 18f, dt);
        }

        // (c) Active athletic head/neck awareness: chin tucked away from turf, head slightly lifted when grounded.
        if (_runnerBody.Pos[Head].Y < 0.72f)
        {
            Vector3 headGoal = rNeck + (rUp * 0.80f + Vector3.Up * 0.42f).Normalized() * _runnerBody.HeadLen;
            PullParticle(_runnerBody, Head, headGoal, stiffness: 22f, dt);
        }

        // (d) Post-impact leg relaxation with natural athletic knee bend on the grass.
        if (_age > 0.45f)
        {
            float relax = Mathf.SmoothStep(0.45f, 0.95f, _age);
            PullTowardGroundRelax(_runnerBody, KneeL, AnkleL, relax, dt);
            PullTowardGroundRelax(_runnerBody, KneeR, AnkleR, relax, dt);
        }

        // --- 2. PRIMARY DEFENDER REFLEXES ---
        if (_primaryDefenderBody is not null)
        {
            GetChestFrame(_primaryDefenderBody, out Vector3 dNeck, out Vector3 dLeft, out Vector3 dUp, out Vector3 dFwd);
            Vector3 dSternum = _primaryDefenderBody.Pos[Pelvis].Lerp(dNeck, 0.52f);

            // Chin tuck / head-up awareness so tackler stays alive & looking up after landing.
            if (_primaryDefenderBody.Pos[Head].Y < 0.85f)
            {
                Vector3 dHeadGoal = dNeck + (dUp * 0.78f + Vector3.Up * 0.45f).Normalized() * _primaryDefenderBody.HeadLen;
                PullParticle(_primaryDefenderBody, Head, dHeadGoal, stiffness: 24f, dt);
            }

            // Active wrap arms around carrier's waist/hips through turf impact (0.00 -> 0.56s),
            // transitioning smoothly into an athletic bent-elbow turf push-up / forearm brace (NEVER T-pose!).
            float wrapWeight = 1f - Mathf.SmoothStep(0.46f, 0.70f, _age);
            if (wrapWeight > 0.01f)
            {
                Vector3 rPelvis = _runnerBody.Pos[Pelvis];
                Vector3 runUp = SafeNorm(rNeck - rPelvis, Vector3.Up);
                Vector3 wrapAxis = SafeNorm(rPelvis - dSternum, _initialAxis);
                Vector3 wrapSide = wrapAxis.Cross(runUp);
                wrapSide = wrapSide.LengthSquared() < 0.01f
                    ? SafeNorm(_runnerBody.Pos[HipL] - _runnerBody.Pos[HipR], Vector3.Right)
                    : wrapSide.Normalized();
                float heightMix = _impactKind == TackleImpactKind.ChaseDive ? -0.02f : 0.16f;
                Vector3 wrapCenter = rPelvis + runUp * heightMix;
                Vector3 farAnchor = wrapCenter + wrapAxis * 0.18f;
                Vector3 leftWrapGoal = farAnchor + wrapSide * 0.24f;
                Vector3 rightWrapGoal = farAnchor - wrapSide * 0.24f;
                if (dLeft.Dot(wrapSide) < 0f)
                {
                    (leftWrapGoal, rightWrapGoal) = (rightWrapGoal, leftWrapGoal);
                }

                PullParticle(_primaryDefenderBody, WristL, leftWrapGoal, stiffness: 42f * wrapWeight, dt);
                PullParticle(_primaryDefenderBody, WristR, rightWrapGoal, stiffness: 42f * wrapWeight, dt);
            }

            // Athletic forearm/hand brace under chest & shoulders once wrap releases (elbows bent ~85°, zero starfish!).
            float braceWeight = Mathf.SmoothStep(0.45f, 0.72f, _age);
            if (braceWeight > 0.01f)
            {
                Vector3 lHandBrace = dSternum + dLeft * 0.22f + dFwd * 0.24f + dUp * 0.08f;
                Vector3 rHandBrace = dSternum - dLeft * 0.22f + dFwd * 0.24f + dUp * 0.08f;
                Vector3 lElbowBrace = dSternum + dLeft * 0.36f + dFwd * 0.04f - dUp * 0.06f;
                Vector3 rElbowBrace = dSternum - dLeft * 0.36f + dFwd * 0.04f - dUp * 0.06f;
                lHandBrace.Y = Mathf.Max(0.08f, lHandBrace.Y);
                rHandBrace.Y = Mathf.Max(0.08f, rHandBrace.Y);
                lElbowBrace.Y = Mathf.Max(0.10f, lElbowBrace.Y);
                rElbowBrace.Y = Mathf.Max(0.10f, rElbowBrace.Y);

                PullParticle(_primaryDefenderBody, WristL, lHandBrace, stiffness: 28f * braceWeight, dt);
                PullParticle(_primaryDefenderBody, WristR, rHandBrace, stiffness: 28f * braceWeight, dt);
                PullParticle(_primaryDefenderBody, ElbowL, lElbowBrace, stiffness: 22f * braceWeight, dt);
                PullParticle(_primaryDefenderBody, ElbowR, rElbowBrace, stiffness: 22f * braceWeight, dt);
            }

            if (_age > 0.55f)
            {
                float defRelax = Mathf.SmoothStep(0.55f, 1.05f, _age);
                PullTowardGroundRelax(_primaryDefenderBody, KneeL, AnkleL, defRelax, dt);
                PullTowardGroundRelax(_primaryDefenderBody, KneeR, AnkleR, defRelax, dt);
            }
        }
    }

    private static void PullParticle(ArticulatedBody body, int idx, Vector3 target, float stiffness, float dt)
    {
        Vector3 delta = target - body.Pos[idx];
        // Critically damped internal muscle force with Newton's 3rd Law reaction on the torso so muscles never self-propel.
        Vector3 accel = (delta * stiffness - (body.Vel[idx] - body.Vel[Chest]) * (Mathf.Sqrt(stiffness) * 1.15f)).LimitLength(24f);
        body.Vel[idx] += accel * dt;
        float reactionScale = body.InvMass[Chest] / body.InvMass[idx];
        body.Vel[Chest] -= accel * (reactionScale * dt);
    }

    private static void PullTowardGroundRelax(ArticulatedBody body, int kneeIdx, int ankleIdx, float weight, float dt)
    {
        if (body.Pos[ankleIdx].Y > 0.30f)
        {
            body.Vel[ankleIdx].Y -= 4.5f * weight * dt;
        }

        if (body.Pos[kneeIdx].Y > 0.32f)
        {
            body.Vel[kneeIdx].Y -= 3.0f * weight * dt;
        }
    }

    private void SolveTacklerWrapGrip(ArticulatedBody defender, ArticulatedBody runner)
    {
        // Symmetric Newton's-3rd-law waist tether keeps tackler engaged through turf impact (0.0 -> 0.54s)
        // while capsule collisions prevent any overlap.
        float tetherWeight = 1f - Mathf.SmoothStep(0.36f, 0.58f, _age);
        if (tetherWeight <= 0.01f)
        {
            return;
        }

        Vector3 defSternum = defender.Pos[Pelvis].Lerp(defender.Pos[Chest], 0.52f);
        Vector3 d = defSternum - runner.Pos[Pelvis];
        float dist = d.Length();
        float maxWrapDist = 0.58f;
        if (dist > maxWrapDist)
        {
            float wP = defender.InvMass[Pelvis] * 0.48f;
            float wC = defender.InvMass[Chest] * 0.52f;
            float wR = runner.InvMass[Pelvis];
            float denom = wP * 0.48f + wC * 0.52f + wR;
            Vector3 corr = (d / dist) * ((dist - maxWrapDist) * 0.22f * tetherWeight / denom);
            defender.Pos[Pelvis] -= corr * wP;
            defender.Pos[Chest] -= corr * wC;
            runner.Pos[Pelvis] += corr * wR;
        }
    }

    private static void SolveTorsoFrame(ArticulatedBody b)
    {
        // Rigid pelvis triangle (Pelvis, HipL, HipR).
        Dist(b, Pelvis, HipL, b.PelvisToHip, 1f);
        Dist(b, Pelvis, HipR, b.PelvisToHip, 1f);
        Dist(b, HipL, HipR, b.HipWidth, 1f);

        // Rigid upper-torso / shoulder-pads triangle (Chest, ShoulderL, ShoulderR).
        Dist(b, Chest, ShoulderL, b.ChestToShoulder, 1f);
        Dist(b, Chest, ShoulderR, b.ChestToShoulder, 1f);
        Dist(b, ShoulderL, ShoulderR, b.ShoulderWidth, 1f);

        // Spine length (Pelvis -> Chest).
        Dist(b, Pelvis, Chest, b.SpineLen, 1f);

        // Anatomical spine pitch/roll/twist bounding via diagonal hip-to-shoulder soft-clamped distances!
        ClampDist(b, HipL, ShoulderL, b.SideSpineLen * 0.78f, b.SideSpineLen * 1.15f, 0.85f);
        ClampDist(b, HipR, ShoulderR, b.SideSpineLen * 0.78f, b.SideSpineLen * 1.15f, 0.85f);
        ClampDist(b, HipL, ShoulderR, b.CrossSpineLen * 0.82f, b.CrossSpineLen * 1.16f, 0.80f);
        ClampDist(b, HipR, ShoulderL, b.CrossSpineLen * 0.82f, b.CrossSpineLen * 1.16f, 0.80f);
        ClampDist(b, HipL, Chest, b.HipToChestLen * 0.84f, b.HipToChestLen * 1.12f, 0.85f);
        ClampDist(b, HipR, Chest, b.HipToChestLen * 0.84f, b.HipToChestLen * 1.12f, 0.85f);
        ClampDist(b, Pelvis, ShoulderL, b.PelvisToShoulderLen * 0.84f, b.PelvisToShoulderLen * 1.12f, 0.85f);
        ClampDist(b, Pelvis, ShoulderR, b.PelvisToShoulderLen * 0.84f, b.PelvisToShoulderLen * 1.12f, 0.85f);

        // Keep torso twist from ever flipping 180° (ShoulderLeft must stay aligned with HipLeft).
        Vector3 hipLeft = SafeNorm(b.Pos[HipL] - b.Pos[HipR], Vector3.Right);
        Vector3 shLeft = SafeNorm(b.Pos[ShoulderL] - b.Pos[ShoulderR], hipLeft);
        if (hipLeft.Dot(shLeft) < 0.35f)
        {
            Vector3 targetSh = (shLeft + hipLeft * 0.65f).Normalized();
            Vector3 midSh = (b.Pos[ShoulderL] + b.Pos[ShoulderR]) * 0.5f;
            float halfW = b.ShoulderWidth * 0.5f;
            b.Pos[ShoulderL] = b.Pos[ShoulderL].Lerp(midSh + targetSh * halfW, 0.35f);
            b.Pos[ShoulderR] = b.Pos[ShoulderR].Lerp(midSh - targetSh * halfW, 0.35f);
        }
    }

    private static void SolveBoneLengths(ArticulatedBody b)
    {
        // Head / neck.
        Dist(b, Chest, Head, b.HeadLen, 1f);

        // Left & right legs.
        Dist(b, HipL, KneeL, b.ThighLen, 1f);
        Dist(b, KneeL, AnkleL, b.ShinLen, 1f);
        Dist(b, AnkleL, ToeL, b.FootLen, 0.95f);

        Dist(b, HipR, KneeR, b.ThighLen, 1f);
        Dist(b, KneeR, AnkleR, b.ShinLen, 1f);
        Dist(b, AnkleR, ToeR, b.FootLen, 0.95f);

        // Left & right arms.
        Dist(b, ShoulderL, ElbowL, b.UpperArmLen, 1f);
        Dist(b, ElbowL, WristL, b.ForearmLen, 1f);

        Dist(b, ShoulderR, ElbowR, b.UpperArmLen, 1f);
        Dist(b, ElbowR, WristR, b.ForearmLen, 1f);
    }

    private static void SolveAnatomicalJointLimits(ArticulatedBody b)
    {
        GetPelvisFrame(b, out Vector3 pLeft, out Vector3 pUp, out Vector3 pFwd);
        GetChestFrame(b, out _, out Vector3 cLeft, out Vector3 cUp, out Vector3 cFwd);

        // 1. Neck cone limit: Head stays within 35° of Chest up-axis (never bends into chest or snaps back).
        EnforceCone(b, Chest, Head, cUp, maxAngleRadians: 0.62f, stiffness: 0.75f);

        // 2. Hip cone limits: thighs can swing forward up to ~110°, back ~30°, outward ~48°, never fold behind spine!
        Vector3 hipAxisL = (-pUp * 0.80f + pFwd * 0.54f + pLeft * 0.22f).Normalized();
        Vector3 hipAxisR = (-pUp * 0.80f + pFwd * 0.54f - pLeft * 0.22f).Normalized();
        EnforceCone(b, HipL, KneeL, hipAxisL, maxAngleRadians: 1.18f, stiffness: 0.65f);
        EnforceCone(b, HipR, KneeR, hipAxisR, maxAngleRadians: 1.18f, stiffness: 0.65f);

        // 3. True anatomical knee hinge (knees bend ONLY backward 0°..136°, NEVER hyperextend forward!).
        EnforceKneeHinge(b, HipL, KneeL, AnkleL, pFwd, pLeft);
        EnforceKneeHinge(b, HipR, KneeR, AnkleR, pFwd, pLeft);

        // 4. Keep toes oriented sensibly relative to shin (prevent ankles bending backward through shin).
        EnforceAnkleAngle(b, KneeL, AnkleL, ToeL, pFwd);
        EnforceAnkleAngle(b, KneeR, AnkleR, ToeR, pFwd);

        // 5. Shoulder cone limits (broad human ROM, prevents arm dislocating behind back).
        Vector3 shAxisL = (-cUp * 0.35f + cFwd * 0.58f + cLeft * 0.74f).Normalized();
        Vector3 shAxisR = (-cUp * 0.35f + cFwd * 0.58f - cLeft * 0.74f).Normalized();
        EnforceCone(b, ShoulderL, ElbowL, shAxisL, maxAngleRadians: 1.55f, stiffness: 0.55f);
        EnforceCone(b, ShoulderR, ElbowR, shAxisR, maxAngleRadians: 1.55f, stiffness: 0.55f);

        // 6. Anatomical elbow hinge (prevents elbows bending backward).
        EnforceElbowHinge(b, ShoulderL, ElbowL, WristL, cFwd, cUp, cLeft);
        EnforceElbowHinge(b, ShoulderR, ElbowR, WristR, cFwd, cUp, -cLeft);
    }

    private static void EnforceKneeHinge(ArticulatedBody b, int hip, int knee, int ankle,
        Vector3 pelvisFwd, Vector3 pelvisLeft)
    {
        Vector3 thighDir = SafeNorm(b.Pos[knee] - b.Pos[hip], Vector3.Down);
        Vector3 shinVec = b.Pos[ankle] - b.Pos[knee];
        float shinLen = shinVec.Length();
        if (shinLen < 0.01f)
        {
            return;
        }

        Vector3 shinDir = shinVec / shinLen;
        // Anatomical knee forward direction = pelvis forward projected perpendicular to thigh.
        Vector3 kneeFwd = pelvisFwd - thighDir * pelvisFwd.Dot(thighDir);
        if (kneeFwd.LengthSquared() < 0.01f)
        {
            kneeFwd = pelvisLeft.Cross(thighDir);
        }

        kneeFwd = SafeNorm(kneeFwd, pelvisFwd);
        Vector3 kneeSide = SafeNorm(thighDir.Cross(kneeFwd), pelvisLeft);

        float alongThigh = shinDir.Dot(thighDir);
        float forwardBend = shinDir.Dot(kneeFwd);
        float sideTwist = shinDir.Dot(kneeSide);

        bool modified = false;
        // Forbid forward hyperextension (forwardBend > 0.04) and limit extreme lateral knee twist.
        if (forwardBend > 0.04f)
        {
            forwardBend = 0.04f;
            modified = true;
        }

        if (Mathf.Abs(sideTwist) > 0.24f)
        {
            sideTwist = Mathf.Clamp(sideTwist, -0.24f, 0.24f);
            modified = true;
        }

        // Prevent heel from folding completely inside the glute (> ~138° bend => alongThigh < -0.74).
        if (alongThigh < -0.72f)
        {
            alongThigh = -0.72f;
            modified = true;
        }

        if (modified)
        {
            Vector3 clampedDir = SafeNorm(thighDir * alongThigh + kneeFwd * forwardBend + kneeSide * sideTwist, thighDir);
            Vector3 targetAnkle = b.Pos[knee] + clampedDir * b.ShinLen;
            Vector3 corr = (targetAnkle - b.Pos[ankle]) * 0.60f;
            float wA = b.InvMass[ankle];
            float wK = b.InvMass[knee];
            float sum = wA + wK;
            b.Pos[ankle] += corr * (wA / sum);
            b.Pos[knee] -= corr * (wK / sum);
        }
    }

    private static void EnforceAnkleAngle(ArticulatedBody b, int knee, int ankle, int toe, Vector3 pelvisFwd)
    {
        Vector3 shinDir = SafeNorm(b.Pos[ankle] - b.Pos[knee], Vector3.Down);
        Vector3 footFwd = SafeNorm(pelvisFwd - shinDir * pelvisFwd.Dot(shinDir), pelvisFwd);
        Vector3 idealToeDir = (footFwd * 0.88f + shinDir * 0.47f).Normalized();
        EnforceCone(b, ankle, toe, idealToeDir, maxAngleRadians: 0.78f, stiffness: 0.55f);
    }

    private static void EnforceElbowHinge(ArticulatedBody b, int shoulder, int elbow, int wrist,
        Vector3 chestFwd, Vector3 chestUp, Vector3 sideOut)
    {
        Vector3 upperDir = SafeNorm(b.Pos[elbow] - b.Pos[shoulder], Vector3.Down);
        Vector3 foreVec = b.Pos[wrist] - b.Pos[elbow];
        float foreLen = foreVec.Length();
        if (foreLen < 0.01f)
        {
            return;
        }

        Vector3 foreDir = foreVec / foreLen;
        // Minimum forearm bend: prevent folding into upper arm (< -0.72) or bending backward away from chest front.
        float along = foreDir.Dot(upperDir);
        Vector3 flexDir = SafeNorm((chestFwd + chestUp * 0.25f - sideOut * 0.35f) -
            upperDir * (chestFwd + chestUp * 0.25f - sideOut * 0.35f).Dot(upperDir), chestFwd);
        float bendAmt = foreDir.Dot(flexDir);

        if (bendAmt < -0.18f || along < -0.76f)
        {
            float clampedAlong = Mathf.Max(along, -0.76f);
            float clampedBend = Mathf.Max(bendAmt, -0.18f);
            Vector3 side = foreDir - upperDir * along - flexDir * bendAmt;
            Vector3 clamped = SafeNorm(upperDir * clampedAlong + flexDir * clampedBend + side, upperDir);
            Vector3 targetWrist = b.Pos[elbow] + clamped * b.ForearmLen;
            Vector3 corr = (targetWrist - b.Pos[wrist]) * 0.55f;
            float wW = b.InvMass[wrist];
            float wE = b.InvMass[elbow];
            float sum = wW + wE;
            b.Pos[wrist] += corr * (wW / sum);
            b.Pos[elbow] -= corr * (wE / sum);
        }
    }

    private static void EnforceCone(ArticulatedBody b, int parent, int child, Vector3 axis,
        float maxAngleRadians, float stiffness)
    {
        Vector3 vec = b.Pos[child] - b.Pos[parent];
        float len = vec.Length();
        if (len < 0.001f)
        {
            return;
        }

        Vector3 dir = vec / len;
        float cosAngle = Mathf.Clamp(dir.Dot(axis), -1f, 1f);
        float minCos = Mathf.Cos(maxAngleRadians);
        if (cosAngle >= minCos)
        {
            return;
        }

        Vector3 perp = dir - axis * cosAngle;
        if (perp.LengthSquared() < 1e-6f)
        {
            perp = axis.Cross(Vector3.Up);
            if (perp.LengthSquared() < 1e-6f)
            {
                perp = axis.Cross(Vector3.Right);
            }
        }

        Vector3 clampedDir = (axis * minCos + perp.Normalized() * Mathf.Sin(maxAngleRadians)).Normalized();
        Vector3 target = b.Pos[parent] + clampedDir * len;
        Vector3 corr = (target - b.Pos[child]) * stiffness;
        float wP = b.InvMass[parent];
        float wC = b.InvMass[child];
        float sum = wP + wC;
        b.Pos[child] += corr * (wC / sum);
        b.Pos[parent] -= corr * (wP / sum);
    }

    private static void SolveSelfCollisions(ArticulatedBody b)
    {
        // Keep left & right knees/ankles from crossing through each other.
        MinDist(b, KneeL, KneeR, 0.21f, 0.7f);
        MinDist(b, AnkleL, AnkleR, 0.17f, 0.7f);

        // Keep wrists & elbows outside the player's own torso capsule.
        PushPointOutsideSegment(b, WristL, Pelvis, Chest, 0.23f, 0.65f);
        PushPointOutsideSegment(b, WristR, Pelvis, Chest, 0.23f, 0.65f);
        PushPointOutsideSegment(b, ElbowL, Pelvis, Chest, 0.24f, 0.65f);
        PushPointOutsideSegment(b, ElbowR, Pelvis, Chest, 0.24f, 0.65f);
        PushPointOutsideSegment(b, WristL, Chest, Head, 0.20f, 0.65f);
        PushPointOutsideSegment(b, WristR, Chest, Head, 0.20f, 0.65f);
    }

    private static void SolveCarrierBallTuckLeash(ArticulatedBody runner, bool leftTuck)
    {
        // Keep the ball-carrying wrist securely within natural ribcage tuck distance of the sternum
        // (symmetric Newton's-3rd-Law distance cap so the football never flails outward on heavy hits).
        int carryWrist = leftTuck ? WristL : WristR;
        Vector3 sternum = runner.Pos[Pelvis].Lerp(runner.Pos[Chest], 0.52f);
        Vector3 d = runner.Pos[carryWrist] - sternum;
        float dist = d.Length();
        const float maxTuckRadius = 0.34f;
        if (dist <= maxTuckRadius || dist < 1e-5f)
        {
            return;
        }

        float wW = runner.InvMass[carryWrist];
        float wP = runner.InvMass[Pelvis] * 0.48f;
        float wC = runner.InvMass[Chest] * 0.52f;
        float denom = wW + wP * 0.48f + wC * 0.52f;
        Vector3 corr = (d / dist) * ((dist - maxTuckRadius) * 0.55f / denom);
        runner.Pos[carryWrist] -= corr * wW;
        runner.Pos[Pelvis] += corr * wP;
        runner.Pos[Chest] += corr * wC;
    }

    private static void SolveGroundPlane(ArticulatedBody b)
    {
        for (int i = 0; i < TackleBodyPose.LandmarkCount; i++)
        {
            float floorY = b.Radii[i];
            if (b.Pos[i].Y < floorY)
            {
                b.Pos[i].Y = floorY;
            }
        }
    }

    private void ResolveAllBodyCollisions(bool posOnly)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            for (int j = i + 1; j < _bodies.Count; j++)
            {
                ResolveBodyPair(_bodies[i], _bodies[j], posOnly);
            }
        }
    }

    private static void ResolveBodyPair(ArticulatedBody a, ArticulatedBody b, bool posOnly)
    {
        // Broad-phase AABB distance check on Pelvis centers (< 2.8m).
        if (a.Pos[Pelvis].DistanceSquaredTo(b.Pos[Pelvis]) > 9.0f)
        {
            return;
        }

        for (int ci = 0; ci < BodyCapsules.Length; ci++)
        {
            (int a0, int a1, float rA) = BodyCapsules[ci];
            for (int cj = 0; cj < BodyCapsules.Length; cj++)
            {
                (int b0, int b1, float rB) = BodyCapsules[cj];
                float minDist = rA + rB;

                float dist = SegmentSegmentDistance(a.Pos[a0], a.Pos[a1], b.Pos[b0], b.Pos[b1], out float s, out float t);
                if (dist >= minDist)
                {
                    continue;
                }

                Vector3 pA = a.Pos[a0].Lerp(a.Pos[a1], s);
                Vector3 pB = b.Pos[b0].Lerp(b.Pos[b1], t);
                Vector3 normal = dist > 1e-5f
                    ? (pA - pB) / dist
                    : SafeNorm(a.Pos[Pelvis] - b.Pos[Pelvis] + Vector3.Up * 0.1f, Vector3.Up);
                float penetration = minDist - dist;

                // Weight distribution across the 4 capsule endpoints by inverse mass & barycentric coordinates.
                float wa0 = a.InvMass[a0] * (1f - s);
                float wa1 = a.InvMass[a1] * s;
                float wb0 = b.InvMass[b0] * (1f - t);
                float wb1 = b.InvMass[b1] * t;
                float denom = wa0 * (1f - s) + wa1 * s + wb0 * (1f - t) + wb1 * t;
                if (denom < 1e-8f)
                {
                    continue;
                }

                float factor = (posOnly ? 0.65f : 0.42f) * Mathf.Min(penetration, 0.14f) / denom;
                Vector3 push = normal * factor;
                // Split-impulse: transfer 25% into real velocity change and 75% into pure position depenetration
                // (updating PrevPos) so overlapping players separate smoothly without ever exploding apart!
                float posOnlyFraction = posOnly ? 1f : 0.78f;
                Vector3 dA0 = push * wa0;
                Vector3 dA1 = push * wa1;
                Vector3 dB0 = -push * wb0;
                Vector3 dB1 = -push * wb1;
                a.Pos[a0] += dA0;
                a.Pos[a1] += dA1;
                b.Pos[b0] += dB0;
                b.Pos[b1] += dB1;
                a.PrevPos[a0] += dA0 * posOnlyFraction;
                a.PrevPos[a1] += dA1 * posOnlyFraction;
                b.PrevPos[b0] += dB0 * posOnlyFraction;
                b.PrevPos[b1] += dB1 * posOnlyFraction;
            }
        }
    }

    private void PushPosesToActors()
    {
        for (int b = 0; b < _bodies.Count; b++)
        {
            ArticulatedBody body = _bodies[b];
            TackleBodyPose pose = body.BuildPose();
            body.Actor.ApplyPhysicsTacklePose(pose, body.HorizontalTravel);
        }
    }

    private static void Dist(ArticulatedBody b, int i, int j, float restLen, float stiffness)
    {
        Vector3 d = b.Pos[j] - b.Pos[i];
        float len = d.Length();
        if (len < 1e-6f)
        {
            return;
        }

        float w1 = b.InvMass[i];
        float w2 = b.InvMass[j];
        float sum = w1 + w2;
        if (sum < 1e-8f)
        {
            return;
        }

        Vector3 corr = (d / len) * ((len - restLen) * stiffness);
        b.Pos[i] += corr * (w1 / sum);
        b.Pos[j] -= corr * (w2 / sum);
    }

    private static void ClampDist(ArticulatedBody b, int i, int j, float minLen, float maxLen, float stiffness)
    {
        Vector3 d = b.Pos[j] - b.Pos[i];
        float len = d.Length();
        if (len < 1e-6f)
        {
            return;
        }

        float target = Mathf.Clamp(len, minLen, maxLen);
        if (Mathf.Abs(target - len) < 1e-5f)
        {
            return;
        }

        float w1 = b.InvMass[i];
        float w2 = b.InvMass[j];
        float sum = w1 + w2;
        Vector3 corr = (d / len) * ((len - target) * stiffness);
        b.Pos[i] += corr * (w1 / sum);
        b.Pos[j] -= corr * (w2 / sum);
    }

    private static void MinDist(ArticulatedBody b, int i, int j, float minLen, float stiffness)
    {
        Vector3 d = b.Pos[j] - b.Pos[i];
        float len = d.Length();
        if (len >= minLen || len < 1e-6f)
        {
            return;
        }

        float w1 = b.InvMass[i];
        float w2 = b.InvMass[j];
        float sum = w1 + w2;
        Vector3 corr = (d / len) * ((minLen - len) * stiffness);
        b.Pos[i] -= corr * (w1 / sum);
        b.Pos[j] += corr * (w2 / sum);
    }

    private static void PushPointOutsideSegment(ArticulatedBody b, int pointIdx, int segA, int segB,
        float minDist, float stiffness)
    {
        Vector3 ab = b.Pos[segB] - b.Pos[segA];
        float abLenSq = ab.LengthSquared();
        float t = abLenSq > 1e-6f ? Mathf.Clamp((b.Pos[pointIdx] - b.Pos[segA]).Dot(ab) / abLenSq, 0f, 1f) : 0f;
        Vector3 closest = b.Pos[segA] + ab * t;
        Vector3 diff = b.Pos[pointIdx] - closest;
        float dist = diff.Length();
        if (dist >= minDist || dist < 1e-5f)
        {
            return;
        }

        // Exact Newton's-3rd-law XPBD point-vs-segment separation (zero net self-propulsion!).
        float wp = b.InvMass[pointIdx];
        float wa = b.InvMass[segA] * (1f - t);
        float wb = b.InvMass[segB] * t;
        float denom = wp + wa * (1f - t) + wb * t;
        if (denom < 1e-8f)
        {
            return;
        }

        Vector3 push = (diff / dist) * (stiffness * (minDist - dist) / denom);
        b.Pos[pointIdx] += push * wp;
        b.Pos[segA] -= push * wa;
        b.Pos[segB] -= push * wb;
    }

    private static void GetPelvisFrame(ArticulatedBody b, out Vector3 left, out Vector3 up, out Vector3 forward)
    {
        up = SafeNorm(b.Pos[Chest] - b.Pos[Pelvis], Vector3.Up);
        left = SafeNorm(b.Pos[HipL] - b.Pos[HipR], Vector3.Right);
        forward = SafeNorm(left.Cross(up), b.LastTorsoForward);
        if (forward.Dot(b.LastTorsoForward) < -0.2f)
        {
            forward = -forward;
        }
        else
        {
            b.LastTorsoForward = forward;
        }
    }

    private static void GetChestFrame(ArticulatedBody b, out Vector3 origin,
        out Vector3 left, out Vector3 up, out Vector3 forward)
    {
        origin = b.Pos[Chest];
        up = SafeNorm(b.Pos[Chest] - b.Pos[Pelvis], Vector3.Up);
        left = SafeNorm(b.Pos[ShoulderL] - b.Pos[ShoulderR], Vector3.Right);
        forward = SafeNorm(left.Cross(up), b.LastTorsoForward);
        if (forward.Dot(b.LastTorsoForward) < -0.2f)
        {
            forward = -forward;
        }
    }

    /// <summary>Exact closest distance between two 3D line segments [p1,q1] and [p2,q2].</summary>
    private static float SegmentSegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2,
        out float s, out float t)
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
            return p1.DistanceTo(p2);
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
                float denom = a * e - b * b;
                s = denom != 0f ? Mathf.Clamp((b * f - c * e) / denom, 0f, 1f) : 0f;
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

        Vector3 c1 = p1 + d1 * s;
        Vector3 c2 = p2 + d2 * t;
        return c1.DistanceTo(c2);
    }

    private static Vector3 Ground(Vector3 value) => new(value.X, 0f, value.Z);

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-8f && float.IsFinite(lenSq) ? v / Mathf.Sqrt(lenSq) : fallback;
    }

    private sealed class ArticulatedBody
    {
        public readonly ContactActor Actor;
        public readonly Vector3 InitialPelvisHoriz;
        public readonly Vector3[] Pos = new Vector3[TackleBodyPose.LandmarkCount];
        public readonly Vector3[] PrevPos = new Vector3[TackleBodyPose.LandmarkCount];
        public readonly Vector3[] Vel = new Vector3[TackleBodyPose.LandmarkCount];
        public readonly float[] InvMass = new float[TackleBodyPose.LandmarkCount];
        public readonly float[] Radii = new float[TackleBodyPose.LandmarkCount];
        public readonly float TotalMass;
        public readonly bool IsRunner;

        // Authored exact segment lengths measured directly from live skeleton at t=0.
        public readonly float PelvisToHip;
        public readonly float HipWidth;
        public readonly float ChestToShoulder;
        public readonly float ShoulderWidth;
        public readonly float SpineLen;
        public readonly float SideSpineLen;
        public readonly float CrossSpineLen;
        public readonly float HipToChestLen;
        public readonly float PelvisToShoulderLen;
        public readonly float HeadLen;
        public readonly float ThighLen;
        public readonly float ShinLen;
        public readonly float FootLen;
        public readonly float UpperArmLen;
        public readonly float ForearmLen;

        public Vector3 LastTorsoForward;
        public bool ImpactedTurf;

        public ArticulatedBody(ContactActor actor, PlayerSnapshot snap, TackleBodyPose initial,
            Vector3 incomingVel, float massScale, bool isRunner)
        {
            Actor = actor;
            IsRunner = isRunner;
            LastTorsoForward = SafeNorm(initial.TorsoForward, Vector3.Back);

            Pos[Pelvis] = initial.Pelvis;
            Pos[HipL] = initial.HipL;
            Pos[HipR] = initial.HipR;
            Pos[Chest] = initial.Chest;
            Pos[ShoulderL] = initial.ShoulderL;
            Pos[ShoulderR] = initial.ShoulderR;
            Pos[Head] = initial.Head;
            Pos[KneeL] = initial.KneeL;
            Pos[KneeR] = initial.KneeR;
            Pos[AnkleL] = initial.AnkleL;
            Pos[AnkleR] = initial.AnkleR;
            Pos[ToeL] = initial.ToeL;
            Pos[ToeR] = initial.ToeR;
            Pos[ElbowL] = initial.ElbowL;
            Pos[ElbowR] = initial.ElbowR;
            Pos[WristL] = initial.WristL;
            Pos[WristR] = initial.WristR;

            InitialPelvisHoriz = new Vector3(initial.Pelvis.X, 0f, initial.Pelvis.Z);

            // Base anatomical segment masses (kg) totaling ~98 kg before player massScale.
            float[] baseMass =
            [
                18f, 6f, 6f, 22f, 7f, 7f, 6.5f,
                6.5f, 6.5f, 4.2f, 4.2f, 1.4f, 1.4f,
                2.8f, 2.8f, 1.9f, 1.9f
            ];
            float[] baseRadii =
            [
                0.175f, 0.135f, 0.135f, 0.195f, 0.155f, 0.155f, 0.145f,
                0.095f, 0.095f, 0.085f, 0.085f, 0.062f, 0.062f,
                0.078f, 0.078f, 0.065f, 0.065f
            ];

            float sumMass = 0f;
            for (int i = 0; i < TackleBodyPose.LandmarkCount; i++)
            {
                float m = baseMass[i] * massScale;
                sumMass += m;
                InvMass[i] = 1f / m;
                Radii[i] = baseRadii[i];
                PrevPos[i] = Pos[i];
                Vel[i] = incomingVel;
            }

            TotalMass = sumMass;

            // Measure exact bone lengths from live skeleton so there is zero stretch or pop!
            PelvisToHip = Mathf.Max(0.08f, (Pos[Pelvis].DistanceTo(Pos[HipL]) + Pos[Pelvis].DistanceTo(Pos[HipR])) * 0.5f);
            HipWidth = Mathf.Max(0.18f, Pos[HipL].DistanceTo(Pos[HipR]));
            ChestToShoulder = Mathf.Max(0.14f, (Pos[Chest].DistanceTo(Pos[ShoulderL]) + Pos[Chest].DistanceTo(Pos[ShoulderR])) * 0.5f);
            ShoulderWidth = Mathf.Max(0.32f, Pos[ShoulderL].DistanceTo(Pos[ShoulderR]));
            SpineLen = Mathf.Max(0.36f, Pos[Pelvis].DistanceTo(Pos[Chest]));
            SideSpineLen = Mathf.Max(0.36f, (Pos[HipL].DistanceTo(Pos[ShoulderL]) + Pos[HipR].DistanceTo(Pos[ShoulderR])) * 0.5f);
            CrossSpineLen = Mathf.Max(0.42f, (Pos[HipL].DistanceTo(Pos[ShoulderR]) + Pos[HipR].DistanceTo(Pos[ShoulderL])) * 0.5f);
            HipToChestLen = Mathf.Max(0.36f, (Pos[HipL].DistanceTo(Pos[Chest]) + Pos[HipR].DistanceTo(Pos[Chest])) * 0.5f);
            PelvisToShoulderLen = Mathf.Max(0.40f, (Pos[Pelvis].DistanceTo(Pos[ShoulderL]) + Pos[Pelvis].DistanceTo(Pos[ShoulderR])) * 0.5f);
            HeadLen = Mathf.Max(0.16f, Pos[Chest].DistanceTo(Pos[Head]));
            ThighLen = Mathf.Max(0.32f, (Pos[HipL].DistanceTo(Pos[KneeL]) + Pos[HipR].DistanceTo(Pos[KneeR])) * 0.5f);
            ShinLen = Mathf.Max(0.32f, (Pos[KneeL].DistanceTo(Pos[AnkleL]) + Pos[KneeR].DistanceTo(Pos[AnkleR])) * 0.5f);
            FootLen = Mathf.Max(0.14f, (Pos[AnkleL].DistanceTo(Pos[ToeL]) + Pos[AnkleR].DistanceTo(Pos[ToeR])) * 0.5f);
            UpperArmLen = Mathf.Max(0.22f, (Pos[ShoulderL].DistanceTo(Pos[ElbowL]) + Pos[ShoulderR].DistanceTo(Pos[ElbowR])) * 0.5f);
            ForearmLen = Mathf.Max(0.20f, (Pos[ElbowL].DistanceTo(Pos[WristL]) + Pos[ElbowR].DistanceTo(Pos[WristR])) * 0.5f);
        }

        public Vector3 HorizontalTravel => new(Pos[Pelvis].X - InitialPelvisHoriz.X, 0f, Pos[Pelvis].Z - InitialPelvisHoriz.Z);

        public TackleBodyPose BuildPose() => new(
            Pos[Pelvis], Pos[HipL], Pos[HipR],
            Pos[Chest], Pos[ShoulderL], Pos[ShoulderR], Pos[Head],
            Pos[KneeL], Pos[KneeR], Pos[AnkleL], Pos[AnkleR], Pos[ToeL], Pos[ToeR],
            Pos[ElbowL], Pos[ElbowR], Pos[WristL], Pos[WristR],
            LastTorsoForward);
    }
}

/// <summary>
/// Lightweight, zero-allocation pooled spray of torn grass blades and a little soil, emitted when a tackled body impacts
/// the natural-grass field (no rubber crumb: these stadiums play on grass).
/// Purely cosmetic presentation; never affects gameplay state.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached MultiMeshInstance3D through the scene tree.")]
internal sealed class TackleTurfSpray
{
    private const int Capacity = 48;
    private readonly MultiMesh _mesh;
    private readonly MultiMeshInstance3D _instance;
    private readonly Vector3[] _pos = new Vector3[Capacity];
    private readonly Vector3[] _vel = new Vector3[Capacity];
    private readonly float[] _life = new float[Capacity];
    private readonly float[] _maxLife = new float[Capacity];
    private readonly float[] _scale = new float[Capacity];
    private int _cursor;
    private int _activeCount;
    private uint _rng = 0x9E3779B9u;

    public TackleTurfSpray(Node3D scene)
    {
        // Thin blade-shaped slivers rather than chunky cubes, so a burst reads as torn grass, not debris.
        var crumb = new BoxMesh
        {
            Size = new Vector3(0.012f, 0.005f, 0.055f),
            Material = new StandardMaterial3D
            {
                VertexColorUseAsAlbedo = true,
                Roughness = 0.92f
            }
        };
        _mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            InstanceCount = Capacity,
            Mesh = crumb
        };
        for (int i = 0; i < Capacity; i++)
        {
            _mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.Zero), Vector3.Zero));
            _mesh.SetInstanceColor(i, SprayColor(i));
        }

        _instance = new MultiMeshInstance3D
        {
            Name = "TackleTurfSpray",
            Multimesh = _mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_instance);
    }

    public void Reset()
    {
        _activeCount = 0;
        _instance.Visible = false;
        for (int i = 0; i < Capacity; i++)
        {
            _life[i] = 0f;
            _mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.Zero), Vector3.Zero));
        }
    }

    public void EmitBurst(Vector3 impactPoint, Vector3 slideVelocity)
    {
        const int burst = 16;
        Vector3 carry = slideVelocity.LimitLength(5.5f) * 0.45f;
        for (int k = 0; k < burst; k++)
        {
            int idx = _cursor;
            _cursor = (_cursor + 1) % Capacity;
            float angle = NextFloat() * Mathf.Tau;
            float spread = 0.65f + NextFloat() * 1.95f;
            float lift = 1.15f + NextFloat() * 1.85f;
            _pos[idx] = impactPoint + new Vector3(Mathf.Cos(angle) * 0.14f, 0.03f, Mathf.Sin(angle) * 0.14f);
            _vel[idx] = carry + new Vector3(Mathf.Cos(angle) * spread, lift, Mathf.Sin(angle) * spread);
            _maxLife[idx] = 0.42f + NextFloat() * 0.34f;
            _life[idx] = _maxLife[idx];
            _scale[idx] = 0.70f + NextFloat() * 0.85f;
            _mesh.SetInstanceColor(idx, SprayColor(k));
        }

        _activeCount = Capacity;
        _instance.Visible = true;
    }

    /// <summary>Mostly grass greens in a few shades, with every fourth sliver a clod of dark soil.</summary>
    private static Color SprayColor(int index) => (index % 4) switch
    {
        0 => new Color("#3f7d31"),
        1 => new Color("#4f9139"),
        2 => new Color("#2e6427"),
        _ => new Color("#4a3a27")
    };

    public void Advance(float dt)
    {
        if (_activeCount == 0 || dt <= 0f)
        {
            return;
        }

        int alive = 0;
        for (int i = 0; i < Capacity; i++)
        {
            if (_life[i] <= 0f)
            {
                continue;
            }

            _life[i] -= dt;
            if (_life[i] <= 0f)
            {
                _life[i] = 0f;
                _mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.Zero), Vector3.Zero));
                continue;
            }

            alive++;
            _vel[i].Y -= 9.81f * dt;
            _pos[i] += _vel[i] * dt;
            if (_pos[i].Y < 0.012f)
            {
                _pos[i].Y = 0.012f;
                _vel[i].Y = Mathf.Abs(_vel[i].Y) * 0.18f;
                _vel[i].X *= 0.62f;
                _vel[i].Z *= 0.62f;
            }

            float fade = Mathf.Clamp(_life[i] / Mathf.Max(0.01f, _maxLife[i]), 0f, 1f);
            float s = _scale[i] * Mathf.SmoothStep(0f, 0.35f, fade);
            Basis basis = Basis.FromEuler(new Vector3(_life[i] * 8f + i, _life[i] * 6f, i * 0.7f)).Scaled(new Vector3(s, s, s));
            _mesh.SetInstanceTransform(i, new Transform3D(basis, _pos[i]));
        }

        _activeCount = alive;
        if (alive == 0)
        {
            _instance.Visible = false;
        }
    }

    private float NextFloat()
    {
        _rng ^= _rng << 13;
        _rng ^= _rng >> 17;
        _rng ^= _rng << 5;
        return (_rng & 0x00FFFFFFu) / 16777216f;
    }
}

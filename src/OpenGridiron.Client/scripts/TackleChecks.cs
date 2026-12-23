// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// The tackle presentation from choice to rest, run by <c>--tackle-check</c>: which tackle is picked and why, that every
/// clip it can ask for exists, and that the bodies meet on time, hold on, keep their momentum, land and stay finite. The
/// scripted tackles of <see cref="TackleScenario"/> go through the same <see cref="ContactView"/> as a game.
/// </summary>
internal static class TackleChecks
{
    private const double Frame = 1.0 / 60;

    private static readonly TackleAthlete Runner = new(Vector3.Zero, new Vector3(0, 0, 6.5f), Vector3.Back, 98f, 1.80f, 0.72f, 1f, 0.4f);
    private static readonly TackleAthlete Defender = new(Vector3.Zero, Vector3.Zero, Vector3.Forward, 108f, 1.88f, 0.84f, 1f, 0.84f);

    public static void Run(Node3D host)
    {
        CheckDirections();
        CheckSelection();
        CheckSides();
        CheckCarrierMoves();
        CheckAssists();
        CheckRise();
        CheckTuning();
        CheckLayers();
        CheckClips(host);

        var lab = new TackleLab { Name = "TackleChecks" };
        host.AddChild(lab);
        lab.SetProcess(false);
        CheckRigLimits(lab);
        CheckTimeline(lab);
        CheckReplay(lab);
        CheckOutOfReach(lab);
        MotionChecks.Run(lab);
        host.RemoveChild(lab);
        lab.Free();
        GD.Print("OPENGRIDIRON_TACKLE_OK");
    }

    /// <summary>Facts for a defender at a bearing (degrees, + is the runner's left) running straight at him.</summary>
    private static TackleFacts At(float bearing, float distance = 1.1f, float speed = 6.5f, ulong seed = 1,
        TackleOutcome outcome = TackleOutcome.Completed, float mass = 108f, int bodies = 0)
    {
        // The runner faces +Z, so his left is +X.
        float angle = Mathf.DegToRad(bearing);
        Vector3 out_ = new(Mathf.Sin(angle), 0, Mathf.Cos(angle));
        return new TackleFacts(Runner, Defender with
        {
            Position = out_ * distance,
            Velocity = -out_ * speed,
            Forward = -out_,
            Mass = mass
        }, outcome, BallLeft: false, bodies, Stumbling: false, seed);
    }

    private static void CheckDirections()
    {
        for (int sector = 0; sector < 8; sector++)
        {
            foreach (float off in new[] { -21f, 0f, 21f })
            {
                Require(TackleSelection.Classify(Mathf.DegToRad(sector * 45f + off)) == (ImpactDirection)sector &&
                        TackleSelection.Classify(Mathf.DegToRad(sector * 45f + off - 360f)) == (ImpactDirection)sector,
                    $"Bearing {sector * 45f + off} belongs to {(ImpactDirection)sector}.");
            }
        }

        Require(TackleSelection.Plan(At(0)).Direction == ImpactDirection.Front && TackleSelection.Plan(At(90)).Direction == ImpactDirection.Left &&
                TackleSelection.Plan(At(180)).Direction == ImpactDirection.Rear && TackleSelection.Plan(At(-90)).Direction == ImpactDirection.Right,
            "A plan must name the side the hit came from.");
    }

    private static void CheckSelection()
    {
        Dictionary<TackleFamily, int> front = Count(seed => At(5, seed: seed));
        Dictionary<TackleFamily, int> side = Count(seed => At(90, seed: seed));
        Dictionary<TackleFamily, int> rear = Count(seed => At(175, seed: seed));
        Dictionary<TackleFamily, int> chase = Count(seed => At(175, distance: 1.55f, seed: seed));
        Dictionary<TackleFamily, int> small = Count(seed => At(5, speed: 2f, mass: 70f, seed: seed));
        Dictionary<TackleFamily, int> missed = Count(seed => At(150, distance: 1.6f, seed: seed, outcome: TackleOutcome.Missed));
        Require(front.GetValueOrDefault(TackleFamily.RearDrag) == 0 && front.GetValueOrDefault(TackleFamily.Shoestring) == 0 &&
                front.GetValueOrDefault(TackleFamily.Drive) > 0, "Head on he wraps or drives; he never drags from behind.");
        Require(side.GetValueOrDefault(TackleFamily.Side) > side.Values.Sum() / 3, "From the side the side tackle leads.");
        Require(rear.GetValueOrDefault(TackleFamily.Drive) == 0 && rear.GetValueOrDefault(TackleFamily.Wrap) == 0 &&
                rear.GetValueOrDefault(TackleFamily.RearDrag) > rear.Values.Sum() / 2, "From behind he drags him down.");
        Require(chase.GetValueOrDefault(TackleFamily.Dive) + chase.GetValueOrDefault(TackleFamily.Shoestring) >
                chase.Values.Sum() / 2, "Out of arm's reach from behind he leaves his feet.");
        Require(small.GetValueOrDefault(TackleFamily.LowWrap) > front.GetValueOrDefault(TackleFamily.LowWrap) * 2,
            "Giving away weight, he goes low.");
        Require(missed.GetValueOrDefault(TackleFamily.Hit) == 0, "A committed miss is never drawn as a hit.");
        Require(front.Count > 1 && side.Count > 1, "The same situation must not always look the same.");
        foreach (float bearing in new[] { 0f, 80f, -130f, 180f })
        {
            TackleFacts facts = At(bearing, seed: 77);
            Require(TackleSelection.Plan(facts) == TackleSelection.Plan(facts), "The same facts must give the same plan.");
        }

        // Facts nobody should produce still choose something sane.
        TackleFacts still = At(0) with
        {
            Carrier = Runner with { Velocity = Vector3.Zero },
            Tackler = Defender with { Position = Vector3.Zero, Velocity = Vector3.Zero }
        };
        TacklePlan plan = TackleSelection.Plan(still);
        Require(float.IsFinite(plan.Intensity) && float.IsFinite(plan.EngageSeconds) && still.Travel.IsFinite(),
            "Two men standing on one spot still have a tackle.");
        Require(TackleSelection.Choose([float.NaN, 0f, 2f, float.PositiveInfinity], 0.5f) == 2 && TackleSelection.Choose([0f, 0f], 0.9f) == 0,
            "Bad weights are ignored, not chosen.");

        static Dictionary<TackleFamily, int> Count(Func<ulong, TackleFacts> facts)
        {
            var seen = new Dictionary<TackleFamily, int>();
            for (ulong seed = 1; seed <= 400; seed++)
            {
                TackleFamily family = TackleSelection.Plan(facts(seed)).Family;
                seen[family] = seen.GetValueOrDefault(family) + 1;
            }

            return seen;
        }
    }

    /// <summary>Mirrored situations give mirrored tackles, falls and escapes.</summary>
    private static void CheckSides()
    {
        for (float bearing = 30; bearing <= 150; bearing += 20)
        {
            TackleFacts left = At(bearing, seed: 5);
            TackleFacts right = At(-bearing, seed: 5);
            TacklePlan a = TackleSelection.Plan(left);
            TacklePlan b = TackleSelection.Plan(right);
            Require(a.Family == b.Family && a.Height == b.Height && a.LeftShoulder != b.LeftShoulder,
                $"Bearing {bearing}: the other side is the same tackle off the other shoulder.");
            Vector3 common = new(0, 0, 2f);
            (TackleFinish fallA, bool sideA) = TackleSelection.Finish(left, a, common);
            (TackleFinish fallB, bool sideB) = TackleSelection.Finish(right, b, common);
            Require(fallA == fallB && sideA && !sideB, $"Bearing {bearing}: the fall mirrors too.");
        }

        // A stiff arm needs the free arm on the tackler's side.
        for (ulong seed = 1; seed <= 200; seed++)
        {
            TackleFacts facts = At(70, seed: seed, outcome: TackleOutcome.BrokenByCarrier);
            TackleEscape free = TackleSelection.Escape(facts, TackleSelection.Plan(facts));
            TackleEscape busy = TackleSelection.Escape(facts with { BallLeft = true }, TackleSelection.Plan(facts));
            Require(free != TackleEscape.StiffArmRight && busy is not (TackleEscape.StiffArmLeft or TackleEscape.StiffArmRight),
                "Nobody stiff-arms with the hand that has the ball.");
        }
    }

    /// <summary>Every carrier-move variant answers to some committed situation, on the side it should be on.</summary>
    private static void CheckCarrierMoves()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ContactActionKind kind in new[] { ContactActionKind.Juke, ContactActionKind.Spin, ContactActionKind.StiffArm,
                     ContactActionKind.Truck, ContactActionKind.Hurdle, ContactActionKind.Dive })
        {
            for (int i = 0; i < 40_000; i++)
            {
                float U(int salt) => TackleSelection.Roll((ulong)i * 2654435761UL + 17UL, salt);
                var facts = new MoveFacts(kind, U(1) * 9.5f, U(2) < 0.5f ? -1f : 1f, U(3) < 0.5f, (MoveMan)(int)(U(4) * 3.99f),
                    (U(5) - 0.5f) * 4f, 0.4f + U(6) * 4f, U(7) * 0.9f, (U(8) - 0.5f) * 0.8f, U(9), U(10) * 12f, U(11) * 40f, U(12) * 40f,
                    U(13) < 0.1f, U(14) < 0.5f, U(15));
                string clip = CarrierMoveSelection.Clip(facts)!;
                seen.Add(clip);
                Require(CarrierMoveSelection.Clip(facts) == clip, "The same facts must give the same move.");
                bool left = clip.EndsWith("Left", StringComparison.Ordinal);
                Require(kind is not (ContactActionKind.Juke or ContactActionKind.Spin) || clip == "JukeHesitation" || left == facts.Side < 0f,
                    $"{clip} goes the way the simulation sent him.");
                Require(!clip.StartsWith("StiffArm", StringComparison.Ordinal) || left != facts.BallLeft, "The free arm does the stiff-arming.");
                Require(kind != ContactActionKind.Dive || left == facts.BallLeft, "The ball stays in the arm it was in.");
                Require(!(clip.StartsWith("DiveExtended", StringComparison.Ordinal) || clip.StartsWith("DivePylon", StringComparison.Ordinal)) ||
                    facts.GoalMeters < MathF.Max(facts.Speed, 4.5f) * 0.36f, "He reaches only for a line he is going to cross.");
            }
        }

        string[] answers = ["StiffArmFailed", "TruckFailed", "TruckMutual", "StiffArmed", "Trucked", "SpinFailed", "HurdleDivingDefender",
            "HurdlePartialContact", "HurdleFailed", "DiveRecovery"];
        string[] unreachable = [.. ContactAnimationPlan.RunnerClips.Where(clip => !seen.Contains(clip) &&
            !answers.Contains(clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip))];
        Require(unreachable.Length == 0, $"No situation asks for {string.Join(", ", unreachable)}.");
        Require(seen.All(ContactAnimationPlan.RunnerClips.Contains), "Every chosen move is in the library list.");
    }

    private static void CheckAssists()
    {
        for (ulong seed = 1; seed <= 200; seed++)
        {
            foreach (float bearing in new[] { 0f, 100f, 180f })
            {
                TackleFacts facts = At(bearing, seed: seed, bodies: 1);
                Require(TackleSelection.Assist(facts, lowTaken: true, highTaken: false, down: false) is not (AssistRole.LowWrap or AssistRole.LegCollect) &&
                        TackleSelection.Assist(facts, lowTaken: false, highTaken: true, down: false) != AssistRole.HighWrap,
                    "Two defenders must not take the same part of him.");
                Require(TackleSelection.Assist(facts, false, false, down: true) == AssistRole.LatePile, "After the fall he only piles on.");
            }
        }

        Require(TackleSelection.Assist(At(40, distance: 1.9f), false, false, false) == AssistRole.Failed, "Too far away is no help.");
    }

    /// <summary>The rise starts from how he lies.</summary>
    private static void CheckRise()
    {
        Expect(Pose(Vector3.Forward, Vector3.Down), "GetUp");
        Expect(Pose(Vector3.Forward, Vector3.Up), "GetUpSupine");
        Expect(Pose(Vector3.Forward, Vector3.Right), "GetUpSide", "GetUpSideLeft");
        Expect(Pose(Vector3.Forward, Vector3.Left), "GetUpSide", "GetUpSideLeft");
        Require(ContactAnimationPlan.Rise(Pose(Vector3.Forward, Vector3.Right)).Clip != ContactAnimationPlan.Rise(Pose(Vector3.Forward, Vector3.Left)).Clip,
            "The two sides rise differently.");
        Expect(Pose(Vector3.Up, Vector3.Forward), "GetUpSeated");
        Expect(Pose(Vector3.Up, Vector3.Forward, height: 0.5f), "GetUpKneeling");
        Expect(Pose((Vector3.Up * 0.7f + Vector3.Forward * 0.7f).Normalized(), (Vector3.Forward * 0.7f + Vector3.Down * 0.7f).Normalized()), "GetUp");

        static void Expect(TackleBodyPose pose, params string[] clips)
        {
            (string clip, Vector3 facing) = ContactAnimationPlan.Rise(pose);
            Require(clips.Contains(clip) && facing.IsFinite() && facing.Length() > 0.1f && MathF.Abs(facing.Y) < 1e-3f,
                $"Expected {string.Join(" or ", clips)}, not {clip} facing {facing}.");
        }

        // A straight body whose head points along `up` and whose chest faces `front`.
        static TackleBodyPose Pose(Vector3 up, Vector3 front, float height = 0.2f)
        {
            Vector3 left = up.Cross(front);
            Vector3 P(float x, float y) => new Vector3(0, height, 0) + left * x + up * y;
            return new TackleBodyPose(P(0, 0), P(0.1f, 0), P(-0.1f, 0), P(0, 0.5f), P(0.2f, 0.45f), P(-0.2f, 0.45f), P(0, 0.7f),
                P(0.1f, -0.4f), P(-0.1f, -0.4f), P(0.1f, -0.8f), P(-0.1f, -0.8f), P(0.1f, -0.9f), P(-0.1f, -0.9f), P(0.3f, 0.2f),
                P(-0.3f, 0.2f), P(0.3f, 0), P(-0.3f, 0), front, P(0, 0.17f));
        }
    }

    private static void CheckTuning()
    {
        TackleTuning.Default.Validate();
        foreach (TackleTuning bad in new[]
                 {
                     TackleTuning.Default with { LungeSpeed = float.NaN }, TackleTuning.Default with { TrunkTone = float.PositiveInfinity },
                     TackleTuning.Default with { GripBreakMeters = -1f }, TackleTuning.Default with { MaximumBodies = 40 }
                 })
        {
            bool refused = false;
            try
            {
                bad.Validate();
            }
            catch (ArgumentOutOfRangeException)
            {
                refused = true;
            }

            Require(refused, "Tuning that would break the solver must be refused when it is loaded.");
        }
    }

    private static void CheckLayers()
    {
        foreach (TackleImpactPart part in Enum.GetValues<TackleImpactPart>())
        {
            (_, float soft, float pitch) = PlayAudio.ResolveTackleLayer(part, 0.5f);
            (_, float loud, _) = PlayAudio.ResolveTackleLayer(part, 9f);
            Require(soft > 0f && loud > soft && loud <= 1f && pitch is > 0.5f and < 1.5f, $"{part} gets louder with speed, within range.");
        }
    }

    /// <summary>Everything selection can ask for is in the asset, and an older asset falls back instead of failing.</summary>
    private static void CheckClips(Node3D host)
    {
        var actor = new ContactActor(host, Standing, Colors.Blue, allowRig: true, 1.85f, 0.4f, "LB");
        var known = actor.Clips.ToHashSet(StringComparer.Ordinal);
        bool rigged = actor.HasRig;
        string[] older = [ContactAnimationPlan.TackleWrap, ContactAnimationPlan.TackleDive];
        foreach (bool left in new[] { false, true })
        {
            foreach (TackleFamily family in Enum.GetValues<TackleFamily>())
            {
                foreach (ContactHeight height in Enum.GetValues<ContactHeight>())
                {
                    var plan = new TacklePlan(family, height, left, ImpactDirection.Front, 0.5f, 0.2f);
                    (string strike, float impact) = ContactAnimationPlan.Strike(plan, actor.Clips);
                    Has(strike);
                    Has(ContactAnimationPlan.HoldClip(plan));
                    Require(impact is > 0.05f and < 0.7f, $"{strike} lands at {impact} s.");
                    Require(older.Contains(ContactAnimationPlan.Strike(plan, older).Clip), $"{family} needs a fallback.");
                }
            }

            foreach (TackleFinish finish in Enum.GetValues<TackleFinish>())
            {
                Has(ContactAnimationPlan.FinishClip(finish, left, carrier: true));
                Has(ContactAnimationPlan.FinishClip(finish, left, carrier: false));
                Has(ContactAnimationPlan.FinishClip(finish, left, carrier: false, assist: true));
            }

            foreach (TackleMissKind miss in Enum.GetValues<TackleMissKind>())
            {
                Has(ContactAnimationPlan.MissClip(miss, left));
            }

            Has(ContactAnimationPlan.Side(ContactAnimationPlan.StumbleMinor, left));
            Has(ContactAnimationPlan.Side(ContactAnimationPlan.StumbleSevere, left));
        }

        foreach (TackleEscape escape in Enum.GetValues<TackleEscape>())
        {
            Has(ContactAnimationPlan.EscapeClips(escape).Carrier);
        }

        foreach (string rise in new[] { "GetUp", "GetUpSupine", "GetUpSide", "GetUpSideLeft", "GetUpKneeling", "GetUpSeated" })
        {
            Has(rise);
        }

        // Asking for a clip that is not there plays the fallback rather than nothing.
        if (rigged)
        {
            actor.BeginTackleContact(leftTuck: false);
            actor.PlayTackleClip("NoSuchClip", 0f, 0.05f, 1f, ContactAnimationPlan.TackleWrap);
            Require(actor.PlayingClip == ContactAnimationPlan.TackleWrap, "A missing tackle clip must fall back.");

            // The shoulder a plan names is the one in front when the clip says the hit lands.
            var pose = new Vector3[TackleBodyPose.LandmarkCount];
            foreach (TackleFamily family in new[] { TackleFamily.Wrap, TackleFamily.Drive, TackleFamily.Side, TackleFamily.Hit, TackleFamily.LowWrap })
            {
                foreach (bool left in new[] { false, true })
                {
                    (string strike, float impact) = ContactAnimationPlan.Strike(
                        new TacklePlan(family, ContactHeight.Mid, left, ImpactDirection.Front, 0.5f, 0.2f), actor.Clips);
                    actor.PlayTackleClip(strike, impact, 0f, 1f, ContactAnimationPlan.TackleWrap);
                    actor.SampleTackleClip(0f, pose);
                    float lead = pose[4].Z - pose[5].Z;
                    Require(left ? lead > 0.02f : lead < -0.02f, $"{strike}: the {(left ? "left" : "right")} shoulder must lead ({lead:F2} m).");
                }
            }

            actor.EndTackleContact(0.1f);
        }

        host.RemoveChild(actor.Root);
        actor.Root.Free();

        void Has(string clip) => Require(!rigged || known.Contains(clip), $"The asset has no {clip}.");
    }

    private static PlayerSnapshot Standing => new(new EntityId(1), new PlayerId(1), new TeamId(1),
        System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, 0);

    /// <summary>The solver and the rig bend the same joints about the same axes.</summary>
    private static void CheckRigLimits(TackleLab lab)
    {
        lab.Load(TackleLabTape.Script(TackleScenario.Library[0]));
        if (lab.View.Actors.Values.First().Hands?.Skeleton is not { } skeleton)
        {
            return;
        }

        Same("Pelvis", "Thigh.L", AnatomicalJointLimits.ThighRestL);
        Same("Pelvis", "Thigh.R", AnatomicalJointLimits.ThighRestR);
        Same("Chest", "UpperArm.L", AnatomicalJointLimits.ArmRestL);
        Same("Chest", "UpperArm.R", AnatomicalJointLimits.ArmRestR);

        void Same(string trunk, string bone, Basis expected)
        {
            Vector3 At(string name) => skeleton.GetBoneGlobalRest(skeleton.FindBone(name)).Origin;
            bool pelvis = trunk == "Pelvis";
            Vector3 up = (At(pelvis ? "Chest" : "Head") - At(trunk)).Normalized();
            Vector3 left = pelvis ? At("Thigh.L") - At("Thigh.R") : At("UpperArm.L") - At("UpperArm.R");
            left = (left - up * left.Dot(up)).Normalized();
            var frame = new Basis(left, up, left.Cross(up));
            Basis rest = frame.Transposed() * skeleton.GetBoneGlobalRest(skeleton.FindBone(bone)).Basis.Orthonormalized();
            float off = MathF.Max(rest.X.AngleTo(expected.X), MathF.Max(rest.Y.AngleTo(expected.Y), rest.Z.AngleTo(expected.Z)));
            Require(off < 0.05f, $"{bone} rests {Mathf.RadToDeg(off):F1} degrees from where the solver has it: {rest}.");
        }
    }

    /// <summary>Every scripted tackle, watched from the approach to the ground.</summary>
    private static void CheckTimeline(TackleLab lab)
    {
        int held = 0, wrapped = 0, gangs = 0;
        foreach (TackleScenario scenario in TackleScenario.Library)
        {
            TackleLabTape tape = TackleLabTape.Script(scenario);
            lab.Load(tape);
            ContactActor carrier = lab.View.Actors[tape.Carrier];
            var pads = new List<(double At, float Speed)>();
            var hitAt = double.NaN;
            lab.View.TackleImpacted = impact =>
            {
                Require(impact.Point.IsFinite() && impact.Velocity.IsFinite() && float.IsFinite(impact.Speed) && impact.Speed >= 0f,
                    $"{scenario.Name}: an impact must be a real place and speed.");
                if (impact.Part == TackleImpactPart.Pads)
                {
                    pads.Add((lab.RelativeSeconds, impact.Speed));
                }
            };
            Vector3? drift = null;
            TackleStage stage = TackleStage.Approach;
            int most = 0;
            bool gripped = false, down = false, settled = false;
            float heldGap = 0f;
            int heldFrames = 0;
            while (lab.RelativeSeconds < 1.05)
            {
                lab.Advance(Frame);
                Require(carrier.BallInLeftArm == scenario.LeftArm, $"{scenario.Name}: the ball must stay in its arm.");
                if (lab.View.Tackle is not { } tackle)
                {
                    (drift, stage) = (null, TackleStage.Approach);
                    continue;
                }

                most = Math.Max(most, tackle.BodyCount);
                Require(tackle.BodyCount <= TackleTuning.Default.MaximumBodies, $"{scenario.Name}: too many bodies.");
                for (int i = 0; i < tackle.BodyCount; i++)
                {
                    TackleFollowThrough.BodyReadout body = tackle.Read(i);
                    Require(body.Center.IsFinite() && body.Velocity.IsFinite() && body.Velocity.Length() < 14f,
                        $"{scenario.Name}@{lab.RelativeSeconds:F2}: body {i} moves at {body.Velocity}.");
                    Require(body.Center.Y is > 0.05f and < 1.5f, $"{scenario.Name}@{lab.RelativeSeconds:F2}: body {i} is at height {body.Center.Y:F2}.");
                    for (int part = 0; part < TackleFollowThrough.CapsuleCount; part++)
                    {
                        (Vector3 a, Vector3 b, _) = tackle.Capsule(i, part);
                        Require(a.IsFinite() && b.IsFinite() && MathF.Min(a.Y, b.Y) > -0.35f && a.DistanceTo(b) < 0.75f,
                            $"{scenario.Name}@{lab.RelativeSeconds:F2}: body {i} part {part} runs {a} to {b}.");
                    }

                    if (i == 0)
                    {
                        // The hand-over from clip to body carries the speed on; only a new contact may change it sharply.
                        Vector3 flat = TackleSelection.Flat(body.Velocity);
                        if (drift is { } before && tackle.Stage == TackleStage.Takedown && stage == TackleStage.Engaged)
                        {
                            Require(flat.DistanceTo(before) < 1.3f,
                                $"{scenario.Name}: the fall changed his speed from {before} to {flat} in one frame.");
                        }

                        (drift, stage) = (flat, tackle.Stage);
                    }

                    foreach (TackleFollowThrough.HandReadout hand in new[] { body.Left, body.Right })
                    {
                        if (hand.Held)
                        {
                            gripped = true;
                            heldGap += hand.Wrist.DistanceTo(hand.Goal);
                            heldFrames++;
                        }
                    }
                }

                if (double.IsNaN(hitAt) && tackle.ContactAge is not null)
                {
                    hitAt = lab.RelativeSeconds;
                }

                down |= tackle.Finish is not null;
                settled |= tackle.Settled;
            }

            lab.View.TackleImpacted = null;
            if (scenario.Result == TackleLabResult.Missed)
            {
                Require(lab.View.Tackle is null && pads.Count == 0, $"{scenario.Name}: a miss must not touch him.");
                continue;
            }

            Require(!double.IsNaN(hitAt) && hitAt < 0.30 && pads.Count > 0 && Math.Abs(pads[0].At - hitAt) < 2.5 * Frame,
                $"{scenario.Name}: contact at {hitAt:F3} s, heard at {(pads.Count > 0 ? pads[0].At : double.NaN):F3} s.");
            Require(down == (scenario.Result == TackleLabResult.Down), $"{scenario.Name}: the body falls exactly when the play says so.");
            if (scenario.Result == TackleLabResult.Down)
            {
                wrapped++;
                held += gripped ? 1 : 0;
                Require(heldFrames == 0 || heldGap / heldFrames < 0.12f,
                    $"{scenario.Name}: hands that hold are {heldGap / heldFrames * 100f:F0} cm from him.");
            }

            if (scenario.Helpers.Any(helper => helper.Attempts))
            {
                gangs++;
                Require(most == 2 + scenario.Helpers.Count, $"{scenario.Name}: {most} bodies took part.");
                CheckRoles(lab, scenario);
            }
        }

        Require(held >= wrapped - 1 && gangs >= 2, $"Tacklers got hold in {held} of {wrapped} tackles.");
    }

    private static void CheckRoles(TackleLab lab, TackleScenario scenario)
    {
        var seen = new HashSet<ContactHeight>();
        TackleFollowThrough tackle = lab.View.Tackle!;
        for (int i = 1; i < tackle.BodyCount; i++)
        {
            TackleFollowThrough.BodyReadout body = tackle.Read(i);
            Require(i == 1 == body.Assist is null, $"{scenario.Name}: exactly one man leads the tackle.");
            seen.Add(body.Plan.Height);
        }

        Require(tackle.BodyCount < 3 || seen.Count > 1, $"{scenario.Name}: they all went for the same part of him.");
    }

    /// <summary>The same facts present the same tackle down to the last landmark, and leave the facts alone.</summary>
    private static void CheckReplay(TackleLab lab)
    {
        foreach (string name in new[] { "head-on-wrap", "gang-three", "dive" })
        {
            TackleLabTape tape = TackleLabTape.Script(TackleScenario.Library.First(s => s.Name == name));
            MatchSnapshot last = tape.Steps[^1].Snapshot;
            System.Numerics.Vector3[] facts = [.. last.Players.Select(player => player.PositionMeters)];
            Vector3[] first = Play(tape);
            Vector3[] second = Play(tape);
            Require(first.Length > 0 && first.SequenceEqual(second), $"{name}: a replay must look the same.");
            Require(facts.SequenceEqual(last.Players.Select(player => player.PositionMeters)), $"{name}: presentation must not move a player.");
        }

        Vector3[] Play(TackleLabTape tape)
        {
            lab.Load(tape);
            while (lab.RelativeSeconds < 0.9)
            {
                lab.Advance(Frame);
            }

            return lab.View.Tackle is not { } tackle ? [] :
                [.. Enumerable.Range(0, tackle.BodyCount).SelectMany(body => Enumerable.Range(0, TackleFollowThrough.CapsuleCount)
                    .Select(part => tackle.Capsule(body, part).A))];
        }
    }

    /// <summary>Hands that cannot reach him never stretch the arm or claim to hold.</summary>
    private static void CheckOutOfReach(TackleLab lab)
    {
        lab.Load(TackleLabTape.Script(TackleScenario.Library[0] with { Separation = 1.6f, DefenderSpeed = 0.5f, CarrierSpeed = 0f, WrapTicks = 60 }));
        ContactView view = lab.View;
        var far = new PlayerSnapshot(new EntityId(2), new PlayerId(2), new TeamId(2), new System.Numerics.Vector3(6, 5, 0), default, 0);
        ContactActor runner = view.Actors[new PlayerId(1)];
        ContactActor tackler = view.Actors[new PlayerId(2)];
        PlayerSnapshot run = new(new EntityId(1), new PlayerId(1), new TeamId(1), System.Numerics.Vector3.Zero, default, 0);
        tackler.UpdatePose(far, far, 1f);
        runner.UpdatePose(run, run, 1f);
        var tackle = new TackleFollowThrough(runner, tackler, TackleFollowThrough.FactsFor(runner, run, tackler, far, 3), null, live: true);
        for (int i = 0; i < 30; i++)
        {
            tackle.Advance((float)Frame);
            TackleFollowThrough.BodyReadout body = tackle.Read(1);
            Require(!body.Left.Held && !body.Right.Held && body.Center.IsFinite() &&
                    body.Left.Wrist.DistanceTo(body.Center) < 1.3f && body.Right.Wrist.DistanceTo(body.Center) < 1.3f,
                "A tackler far away must neither hold on nor stretch.");
        }

        Require(tackle.FellShort, "An attempt that never gets there ends as one.");
        tackle.Release();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Tackle check failed: " + message);
        }
    }
}

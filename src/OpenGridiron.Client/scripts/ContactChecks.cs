// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using NumVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless M3 client check. It drives the real ContactDrill authority through all four scenarios, verifies
/// command rejection and deterministic replay, and exercises the committed-event animation selection.
/// </summary>
internal static class ContactChecks
{
    private const int MaximumTicks = 1600;

    public static void Run(ContactPractice practice, ContactView view, ContactSetup setup, ContactOptions resolved,
        IReadOnlyList<ContactBinding> bindings)
    {
        CheckInputs();
        CheckOptions();
        CheckProfiles();
        CheckAnimationPlan();
        CheckBindings();
        CheckCommandRejections();

        Require(view.HasContactAsset,
            "The M3 contact GLB is not imported; run the Godot --import step after building the client.");
        Require(view.ContactRigCount == view.Actors.Count,
            "Every committed contact participant must resolve the M3 rig for --contact-check.");
        ContactActor riggedActor = view.Actors.Values.First();
        CheckContinuousLocomotion(riggedActor);
        CheckGaitBlend(riggedActor);
        CheckFootPlant(riggedActor);
        CheckBallGrip(view.Ball, riggedActor);
        CheckAnimationBlends(view.Ball, riggedActor);
        CheckBallCarry(view.Ball, riggedActor);
        CheckCarrierAnimations(riggedActor);
        CheckPairedHands(riggedActor, view.Actors.Values.Skip(1).First());
        CheckImpactMotion(riggedActor);
        CheckLineEngagementPolish(practice);
        CheckPairedPoseSampling(riggedActor);
        CheckActivePhysicsTackle(riggedActor, view.Actors.Values.Skip(1).First());
        CheckTackleJointLimits(riggedActor, view.Actors.Values.Skip(1).First(), view.Actors.Values.Skip(2).FirstOrDefault());
        CheckPresentationActions(riggedActor);

        Transcript? presentation = null;
        int terminal = 0;
        foreach (ContactDrillKind drill in Enum.GetValues<ContactDrillKind>())
        {
            ContactOptions options = ForCheck(setup.Options, drill, preserveCounts: drill == setup.Options.Drill);
            Transcript transcript = Execute(options);
            Require(transcript.Ended || transcript.Steps.Count >= MaximumTicks,
                $"{drill} neither reached PracticeRepEnded nor the bounded tick count.");
            terminal += transcript.Ended ? 1 : 0;
            if (drill == setup.Options.Drill)
            {
                presentation = transcript;
            }

            GD.Print($"OPENGRIDIRON_CONTACT_DRILL drill={drill} players={transcript.Initial.Players.Count} " +
                $"ticks={transcript.Steps.Count} ended={transcript.Ended} events={transcript.EventCount} " +
                $"protects={transcript.ProtectsCarrier}");
        }

        Require(presentation is not null, "The selected drill produced a presentation transcript.");
        ContactOptions again = ForCheck(setup.Options, setup.Options.Drill, preserveCounts: true);
        CheckTranscript(presentation!, Execute(again));
        PresentTranscript(resolved, view, bindings, presentation!);
        CheckView(practice, view, presentation!);
        CheckControls(practice, view);
        GD.Print($"OPENGRIDIRON_CONTACT_VIEW players={view.Actors.Count} contact_rigs={view.ContactRigCount} " +
            $"capsules={view.CapsuleCount} unbound={view.UnboundClipCount} drills_ended={terminal}/4 " +
            $"ball_asset={view.HasBallAsset}");
    }

    private static void CheckLineEngagementPolish(Node3D host)
    {
        var options = new ContactOptions(ContactDrillKind.LineBattle, Blockers: 1, Defenders: 1);
        using var drill = ContactDrill.Create(options);
        options = ContactDrill.Resolve(options);
        var blocker = new PlayerId(2);
        var defender = new PlayerId(3);
        PlayerSnapshot[] players =
        [
            new(new EntityId(2), blocker, new TeamId(1), NumVector3.Zero, NumVector3.Zero, 0f),
            new(new EntityId(3), defender, new TeamId(2), new NumVector3(0.72f, 0.36f, 0f), NumVector3.Zero, -Math.PI)
        ];
        MatchSnapshot initial = new(drill.Snapshot.MatchId, new SimulationTick(0), players);
        var motions = new Dictionary<PlayerId, PracticeMotion> { [blocker] = default, [defender] = default };

        foreach (bool allowRig in new[] { true, false })
        {
            var scene = new Node3D();
            host.AddChild(scene);
            try
            {
                var view = new ContactView(scene, initial, drill.Configuration, options, ContactDebug.Off,
                    [], Colors.Blue, Colors.Red, manageHud: false, allowRig: allowRig);
                var marker = scene.GetNode<MeshInstance3D>("BlockMatchupRing");
                var verdict = scene.GetNode<Label3D>("BlockMatchupLeverage");
                ContactActor ol = view.Actors[blocker];
                ContactActor dl = view.Actors[defender];
                Require(ol.ShowingRig == allowRig && dl.ShowingRig == allowRig,
                    "The line presentation exercises an imported rig and a plain capsule without a rig.");
                Transform3D olRoot = ol.Root.Transform;
                Transform3D dlRoot = dl.Root.Transform;

                MatchSnapshot block = MakeEngagement(1, EngagementLeverage.BlockerAdvantage);
                view.Commit(new StepResult(block,
                    [new SimulationEvent(block.Tick, 0, SimulationEventKind.ContactEngaged, blocker)], []),
                    initial, motions, null);
                Present(initial, block, blocker);
                Advance(ol, dl, 18);
                Vector3 drive = (dlRoot.Origin - olRoot.Origin).Normalized();
                float olLeadingLean = (olRoot.Basis * ol.ContactVisualTransform.Basis.Y).Dot(drive);
                float dlTrailingLean = (dlRoot.Basis * dl.ContactVisualTransform.Basis.Y).Dot(-drive);
                Require(olLeadingLean > 0.10f && dlTrailingLean > 0.01f && olLeadingLean > dlTrailingLean,
                    "Both actors lean toward the committed opponent, with the leading actor driving harder.");
                Require((olRoot.Basis * ol.ContactVisualTransform.Basis.Z).Dot(drive) > 0.97f &&
                    (dlRoot.Basis * dl.ContactVisualTransform.Basis.Z).Dot(-drive) > 0.97f,
                    "Both contact pivots turn toward an angled matchup.");
                Require(marker.Visible && verdict.Visible && verdict.Text == "WINNING" &&
                    marker.Position.X == dlRoot.Origin.X && marker.Position.Z == dlRoot.Origin.Z,
                    "The controlled blocker sees its opponent marked with winning leverage.");
                Present(block, block, defender);
                Require(marker.Visible && verdict.Text == "LOSING" && marker.Position.X == olRoot.Origin.X,
                    "Switching control relocates the marker and reverses the displayed leverage.");
                Present(block, block, defender, showMatchup: false);
                Require(!marker.Visible && !verdict.Visible, "The optional matchup cue can be hidden during contact.");

                Present(block, block, defender);
                view.ReleaseContactForAfterPlay();
                Require(!marker.Visible && !verdict.Visible, "The whistle clears the matchup cue immediately.");
                Advance(ol, dl, 45);
                Require(ol.ContactVisualTransform.IsEqualApprox(Transform3D.Identity) &&
                    dl.ContactVisualTransform.IsEqualApprox(Transform3D.Identity),
                    "The whistle releases both line pivots before the actors regroup.");

                MatchSnapshot neutral = MakeEngagement(2, EngagementLeverage.Neutral);
                view.Commit(new StepResult(neutral, [], []), block, motions, null);
                Present(block, neutral, defender);
                Require(verdict.Visible && verdict.Text == "EVEN", "An even matchup is named explicitly.");

                MatchSnapshot rush = MakeEngagement(3, EngagementLeverage.DefenderAdvantage);
                view.Commit(new StepResult(rush, [], []), neutral, motions, null);
                Present(neutral, rush, defender);
                Advance(ol, dl, 18);
                Require(verdict.Text == "WINNING" && (dlRoot.Basis * dl.ContactVisualTransform.Basis.Y).Dot(-drive) >
                    (olRoot.Basis * ol.ContactVisualTransform.Basis.Y).Dot(drive),
                    "Committed defender leverage transfers the drive and the marker to the rusher.");

                MatchSnapshot shed = new(initial.MatchId, new SimulationTick(4), players);
                view.Commit(new StepResult(shed, [new SimulationEvent(shed.Tick, 0, SimulationEventKind.BlockShed, defender)], []),
                    rush, motions, null);
                Present(rush, shed, defender);
                Require(!marker.Visible && !verdict.Visible, "The matchup marker disappears on the committed shed.");
                if (allowRig)
                {
                    Require(dl.LastStartedClip is { } won && (won.StartsWith("Shed", StringComparison.Ordinal) ||
                        won.StartsWith("Rush", StringComparison.Ordinal) && won != "RushPunch"),
                        $"A committed shed animates the victorious defender, not {dl.LastStartedClip}.");
                }

                Advance(ol, dl, 6);
                Require(allowRig ? dl.LastStartedClip == dl.PlayingClip || dl.LastStartedClip == dl.LayerClip
                    : ol.ContactVisualTransform.Origin.Length() > 0.05f && dl.ContactVisualTransform.Origin.Length() > 0.05f,
                    $"The body reacts to the shed, including the plain-capsule rusher ({dl.PlayingClip}+{dl.LayerClip} {ol.ContactVisualTransform.Origin} {dl.ContactVisualTransform.Origin}).");
                MatchSnapshot apart = shed;
                for (int tick = 5; tick < 80; tick++)
                {
                    // Two men this close keep their hands up until the play moves on; it does, tick by tick.
                    MatchSnapshot next = new(initial.MatchId, new SimulationTick(tick), players);
                    view.Commit(new StepResult(next, [], []), apart, motions, null);
                    Present(apart, next, defender);
                    Advance(ol, dl, 1);
                    apart = next;
                }

                Require(ol.ContactVisualTransform.IsEqualApprox(Transform3D.Identity) &&
                    dl.ContactVisualTransform.IsEqualApprox(Transform3D.Identity),
                    $"Both visuals release the engagement pose after the shed ({ol.ContactVisualTransform}, {dl.ContactVisualTransform}).");
                Require(ol.Root.Transform == olRoot && dl.Root.Transform == dlRoot,
                    "Leverage changes and block sheds leave committed player position and heading intact.");
                if (allowRig)
                {
                    // A blocker shows he is beaten when the man he had is by him.
                    view.Commit(new StepResult(rush, [], []), shed, motions, null);
                    view.Commit(new StepResult(shed, [new SimulationEvent(shed.Tick, 0, SimulationEventKind.BlockShed, defender)], []),
                        rush, motions, null);
                    var past = new MatchSnapshot(initial.MatchId, new SimulationTick(90), [.. players.Select(player => player.PlayerId == defender
                        ? new PlayerSnapshot(player.EntityId, player.PlayerId, player.TeamId, player.PositionMeters - new NumVector3(1.6f, 0.4f, 0),
                            player.VelocityMetersPerSecond, player.HeadingRadians) : player)]);
                    view.Commit(new StepResult(past, [], []), shed, motions, null);
                    Present(shed, past, defender);
                    Require(ol.LastStartedClip?.StartsWith("Block", StringComparison.Ordinal) == true ||
                        ol.LastStartedClip?.StartsWith("OpenFieldMiss", StringComparison.Ordinal) == true,
                        $"The beaten blocker reacts once his man is past him, not with {ol.LastStartedClip}.");
                }

                void Present(MatchSnapshot previous, MatchSnapshot current, PlayerId controlled, bool showMatchup = true) =>
                    view.Present(previous, current, 1f, motions, false, controlled, null, null,
                        CommandRejection.None, string.Empty, default, showMatchup);
            }
            finally
            {
                scene.Free();
            }
        }

        GD.Print("OPENGRIDIRON_LINE_ENGAGEMENT_OK rig=True plain_capsule=True leverage=True shed=True marker_opt_out=True");

        MatchSnapshot MakeEngagement(long tick, EngagementLeverage leverage) =>
            new(initial.MatchId, new SimulationTick(tick), players, contact: new ContactSnapshot(
                [new PlayerContactSnapshot(blocker, ContactStatus.Engaged, 1f),
                 new PlayerContactSnapshot(defender, ContactStatus.Engaged, 1f)],
                [new EngagementSnapshot(blocker, defender, leverage, new SimulationTick(1))]));

        static void Advance(ContactActor blocker, ContactActor defender, int frames)
        {
            for (int frame = 0; frame < frames; frame++)
            {
                blocker.AdvanceAnimation(1.0 / 60);
                defender.AdvanceAnimation(1.0 / 60);
            }
        }
    }

    private static void CheckPairedPoseSampling(ContactActor actor)
    {
        Skeleton3D skeleton = actor.Hands!.Skeleton;
        int pelvis = skeleton.FindBone("Pelvis");
        foreach (string clip in new[] { ContactAnimationPlan.WrapDriveFinish, ContactAnimationPlan.WrapDrivenDown,
                     ContactAnimationPlan.WrapDrivenDownRight })
        {
            actor.Reset();
            actor.StartPairedFinish(clip, defender: clip == ContactAnimationPlan.WrapDriveFinish);
            actor.SamplePairedFinish(Vector3.Zero, 0.12f);
            float drive = skeleton.GetBoneGlobalPose(pelvis).Origin.Y;
            actor.SamplePairedFinish(Vector3.Zero, 0.81f);
            float settle = skeleton.GetBoneGlobalPose(pelvis).Origin.Y;
            Require(drive - settle > 0.30f, $"{clip} must lower the pelvis from drive to settle. {drive:F2} to {settle:F2} m.");
        }

        actor.Reset();
        GD.Print("OPENGRIDIRON_PAIRED_TACKLE_POSES_OK roles=3");
    }

    private static void CheckActivePhysicsTackle(ContactActor runner, ContactActor defender)
    {
        Transform3D runnerOrig = runner.Root.Transform;
        Transform3D defenderOrig = defender.Root.Transform;

        (string Name, Vector3 DefPos, NumVector3 DefVel, NumVector3 RunVel, TackleImpactKind Expected)[] scenarios =
        [
            ("ChaseDive", new Vector3(-0.78f, 0f, 0.14f), new NumVector3(7.9f, -0.3f, 0f), new NumVector3(7.2f, 0f, 0f),
                TackleImpactKind.ChaseDive),
            ("FormWrap", new Vector3(0.82f, 0f, 0.05f), new NumVector3(-5.8f, 0f, 0f), new NumVector3(6.4f, 0f, 0f),
                TackleImpactKind.FormWrap),
            ("SideAngle", new Vector3(0.10f, 0f, -0.82f), new NumVector3(1.5f, -6.5f, 0f), new NumVector3(6.8f, 0f, 0f),
                TackleImpactKind.SideAngle)
        ];

        Skeleton3D runSkel = runner.Hands!.Skeleton;
        Skeleton3D defSkel = defender.Hands!.Skeleton;
        int runPelvis = runSkel.FindBone("Pelvis");
        int defPelvis = defSkel.FindBone("Pelvis");

        foreach (var sc in scenarios)
        {
            runner.Reset();
            defender.Reset();
            runner.Root.Transform = new Transform3D(Basis.Identity, Vector3.Zero);
            defender.Root.Transform = new Transform3D(Basis.Identity, sc.DefPos);

            var runHit = new PlayerSnapshot(new EntityId(1), runner.PlayerId, new TeamId(1),
                NumVector3.Zero, sc.RunVel, 0f);
            var defHit = new PlayerSnapshot(new EntityId(2), defender.PlayerId, new TeamId(2),
                new NumVector3(sc.DefPos.X, -sc.DefPos.Z, 0f), sc.DefVel, 0f);

            var tackle = new TackleFollowThrough(defender, runner, defHit, runHit, defHit, runHit);
            Require(tackle.ImpactKind == sc.Expected,
                $"Expected {sc.Expected} for {sc.Name}, got {tackle.ImpactKind}.");
            float startRunHipY = runSkel.ToGlobal(runSkel.GetBoneGlobalPose(runPelvis).Origin).Y;
            float startDefHipY = defSkel.ToGlobal(defSkel.GetBoneGlobalPose(defPelvis).Origin).Y;

            for (int f = 0; f < 75; f++)
            {
                tackle.Advance(1f / 60f);
            }

            float endRunHipY = runSkel.ToGlobal(runSkel.GetBoneGlobalPose(runPelvis).Origin).Y;
            float endDefHipY = defSkel.ToGlobal(defSkel.GetBoneGlobalPose(defPelvis).Origin).Y;
            float runSlide = tackle.RunnerTravel.Length();
            float clearance = tackle.MinimumBodyClearanceMeters();

            Require(runner.Root.Position == Vector3.Zero && defender.Root.Position == sc.DefPos,
                $"{sc.Name}: authoritative roots must remain stationary.");
            Require(startRunHipY - endRunHipY > 0.45f && startDefHipY - endDefHipY > 0.25f,
                $"{sc.Name}: both bodies must drop onto the turf or opponent (run {startRunHipY:F2}->{endRunHipY:F2}, def {startDefHipY:F2}->{endDefHipY:F2}).");
            Require(endRunHipY >= 0.08f && endDefHipY >= 0.08f,
                $"{sc.Name}: pelvis must stay above turf (run {endRunHipY:F2}, def {endDefHipY:F2}).");
            float minSlide = sc.Expected == TackleImpactKind.FormWrap ? 0.30f : 1.15f;
            Require(runSlide > minSlide && runSlide < 4.2f,
                $"{sc.Name}: sprint tackle must carry realistic turf momentum without skating (got {runSlide:F2}m).");
            Require(clearance > -0.06f,
                $"{sc.Name}: defender and runner torsos/helmets must not heavily interpenetrate (clearance={clearance:F3}m).");
            GD.Print(FormattableString.Invariant(
                $"OPENGRIDIRON_PHYSICS_TACKLE_SCENARIO kind={sc.Name} slide_m={runSlide:F2} run_hip_y={endRunHipY:F2} def_hip_y={endDefHipY:F2} clearance_m={clearance:F3}"));
        }

        runner.Root.Transform = runnerOrig;
        defender.Root.Transform = defenderOrig;
        runner.Reset();
        defender.Reset();
        GD.Print("OPENGRIDIRON_PHYSICS_TACKLE_OK scenarios=3");
    }

    /// <summary>
    /// Runs many deterministic physics tackles (hit direction, closing speed, offsets and extra tacklers drawn from fixed
    /// seeds, fixed 60 Hz steps), samples every presented frame of every body and requires each joint's swing–twist to
    /// stay inside <see cref="AnatomicalJointLimits"/>, knees/elbows to hinge forward-only on one axis, and the
    /// ragdoll-to-animation crossfade to take the short way round.
    /// </summary>
    private static void CheckTackleJointLimits(ContactActor runner, ContactActor defender, ContactActor? extra)
    {
        const float Step = 1f / 60f;
        const int Frames = 100;
        const int Scenarios = 36;
        const float TolDeg = 0.75f;
        Transform3D runnerOrig = runner.Root.Transform;
        Transform3D defenderOrig = defender.Root.Transform;
        Transform3D? extraOrig = extra?.Root.Transform;
        var stats = new JointLimitStats();
        uint rng = 0x2545F491u;
        float Next()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng & 0xFFFFFF) / (float)0x1000000;
        }

        for (int s = 0; s < Scenarios; s++)
        {
            runner.Reset();
            defender.Reset();
            extra?.Reset();
            float approach = Mathf.Tau * s / Scenarios + (Next() - 0.5f) * 0.3f;
            float runSpeed = 2f + Next() * 7.5f;
            float defSpeed = 3f + Next() * 6.5f;
            float gap = 0.70f + Next() * 0.2f;
            float runYaw = (Next() - 0.5f) * 0.6f;
            bool solo = s % 9 == 8;
            bool gangTackle = !solo && extra is not null && s % 4 == 1;

            // Runner heads along +X (simulation x); the defender closes from `approach` around him.
            var runVel = new NumVector3(runSpeed * MathF.Cos(runYaw), runSpeed * MathF.Sin(runYaw), 0f);
            var defOffset = new NumVector3(gap * MathF.Cos(approach), gap * MathF.Sin(approach), 0f);
            NumVector3 defVel = -NumVector3.Normalize(defOffset) * defSpeed;
            runner.Root.Transform = new Transform3D(Basis.Identity, Vector3.Zero);
            Vector3 defPos = PracticeField.Point(defOffset);
            defender.Root.Transform = new Transform3D(Basis.Identity, defPos);

            var runHit = new PlayerSnapshot(new EntityId(1), runner.PlayerId, new TeamId(1), NumVector3.Zero, runVel,
                runYaw);
            var defHit = new PlayerSnapshot(new EntityId(2), defender.PlayerId, new TeamId(2), defOffset, defVel,
                MathF.Atan2(defVel.Y, defVel.X));
            List<(ContactActor, PlayerSnapshot, PlayerSnapshot)>? extras = null;
            if (gangTackle)
            {
                var extraOffset = new NumVector3(-defOffset.Y, defOffset.X, 0f);
                extra!.Root.Transform = new Transform3D(Basis.Identity, PracticeField.Point(extraOffset));
                NumVector3 extraVel = -NumVector3.Normalize(extraOffset) * (3f + Next() * 4f);
                var extraHit = new PlayerSnapshot(new EntityId(3), extra.PlayerId, new TeamId(2), extraOffset,
                    extraVel, 0f);
                extras = [(extra, extraHit, extraHit)];
            }

            var tackle = solo
                ? new TackleFollowThrough(null, runner, null, runHit, null, runHit)
                : new TackleFollowThrough(defender, runner, defHit, runHit, defHit, runHit, extras);
            var bodies = new List<ContactActor> { runner };
            if (!solo)
            {
                bodies.Add(defender);
            }

            if (gangTackle)
            {
                bodies.Add(extra!);
            }

            string label = FormattableString.Invariant(
                $"scenario {s} ({tackle.ImpactKind}, approach {Mathf.RadToDeg(approach):F0}deg, run {runSpeed:F1}m/s, def {defSpeed:F1}m/s)");
            foreach (ContactActor body in bodies)
            {
                SampleJointLimits(body.Hands!.Skeleton, label + " frame 0", stats, TolDeg);
            }

            for (int f = 1; f <= Frames; f++)
            {
                tackle.Advance(Step);
                foreach (ContactActor body in bodies)
                {
                    SampleJointLimits(body.Hands!.Skeleton, label + $" frame {f}", stats, TolDeg);
                }
            }

            // Get-up crossfade: the animated pose underneath is stored with every quaternion sign-flipped (the same
            // rotations); a blend that does not take the shortest arc spins limbs through a full turn mid-fade.
            foreach (ContactActor body in bodies)
            {
                Skeleton3D skeleton = body.Hands!.Skeleton;
                TackleRagdollModifier ragdoll = skeleton.GetChildren().OfType<TackleRagdollModifier>().Single();
                var positiveBlend = new Quaternion[skeleton.GetBoneCount()];
                foreach (float weight in new[] { 0.8f, 0.5f, 0.2f })
                {
                    ragdoll.SetBlendWeight(weight);
                    for (int bone = 0; bone < skeleton.GetBoneCount(); bone++)
                    {
                        skeleton.SetBonePoseRotation(bone, skeleton.GetBoneRest(bone).Basis.GetRotationQuaternion());
                    }

                    ragdoll.ApplyPoseNow();
                    for (int bone = 0; bone < skeleton.GetBoneCount(); bone++)
                    {
                        positiveBlend[bone] = skeleton.GetBonePoseRotation(bone);
                    }

                    for (int bone = 0; bone < skeleton.GetBoneCount(); bone++)
                    {
                        skeleton.SetBonePoseRotation(bone, -skeleton.GetBoneRest(bone).Basis.GetRotationQuaternion());
                    }

                    ragdoll.ApplyPoseNow();
                    for (int bone = 0; bone < skeleton.GetBoneCount(); bone++)
                    {
                        float dot = Mathf.Abs(positiveBlend[bone].Dot(skeleton.GetBonePoseRotation(bone)));
                        Require(dot > 0.9999f, "Get-up blend changed when the animation quaternion sign flipped.");
                    }

                    SampleJointLimits(skeleton, label + $" blend {weight:F1}", stats, TolDeg);
                }
            }
        }

        runner.Root.Transform = runnerOrig;
        defender.Root.Transform = defenderOrig;
        if (extra is not null)
        {
            extra.Root.Transform = extraOrig!.Value;
            extra.Reset();
        }

        runner.Reset();
        defender.Reset();
        GD.Print(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_TACKLE_JOINT_LIMITS scenarios={Scenarios} samples={stats.Samples} violations={stats.Violations} " +
            $"knee_flex_deg=[{stats.KneeMin:F1},{stats.KneeMax:F1}] elbow_flex_deg=[{stats.ElbowMin:F1},{stats.ElbowMax:F1}] " +
            $"hinge_off_plane_deg={stats.HingeOffPlane:F1} worst_swing_ratio={stats.WorstSwing:F2} " +
            $"worst_twist_over_deg={stats.WorstTwistOver:F1}"));
        Require(stats.Violations == 0,
            $"Tackle ragdoll joints left their anatomical range {stats.Violations} times; first: {stats.First}");
        GD.Print("OPENGRIDIRON_TACKLE_JOINT_LIMITS_OK");
    }

    private sealed class JointLimitStats
    {
        public int Samples;
        public int Violations;
        public string? First;
        public float KneeMin = float.MaxValue;
        public float KneeMax = float.MinValue;
        public float ElbowMin = float.MaxValue;
        public float ElbowMax = float.MinValue;
        public float HingeOffPlane;
        public float WorstSwing;
        public float WorstTwistOver;

        public void Fail(string message)
        {
            Violations++;
            First ??= message;
        }
    }

    private static void SampleJointLimits(Skeleton3D skeleton, string label, JointLimitStats stats, float tolDeg)
    {
        stats.Samples++;
        foreach (JointLimit entry in AnatomicalJointLimits.Table)
        {
            int bone = skeleton.FindBone(entry.Bone);
            Quaternion rest = skeleton.GetBoneRest(bone).Basis.GetRotationQuaternion();
            JointLimit limit = AnatomicalJointLimits.Resolve(entry, rest);
            Quaternion rel = rest.Inverse() * skeleton.GetBonePoseRotation(bone).Normalized();
            AnatomicalJointLimits.Decompose(rel, out float x, out float z, out float twist);
            float ratio = AnatomicalJointLimits.SwingRatio(limit, x, z);
            if (entry.HingeSign == 0f)
            {
                stats.WorstSwing = Mathf.Max(stats.WorstSwing, ratio);
                if (ratio > 1.02f)
                {
                    stats.Fail(FormattableString.Invariant(
                        $"{label}: {entry.Bone} swing ({Mathf.RadToDeg(x):F0},{Mathf.RadToDeg(z):F0})deg is {ratio:F2}x its cone"));
                }
            }

            float twistOver = Mathf.RadToDeg(Mathf.Abs(twist)) - limit.Twist;
            stats.WorstTwistOver = Mathf.Max(stats.WorstTwistOver, twistOver);
            if (twistOver > tolDeg)
            {
                stats.Fail(FormattableString.Invariant(
                    $"{label}: {entry.Bone} twists {Mathf.RadToDeg(twist):F0}deg (limit ±{limit.Twist:F0})"));
            }

            if (entry.HingeSign != 0f)
            {
                // Geometric hinge test, independent of the swing–twist maths: the child segment must bend about the
                // parent's lateral axis only, forward-flexing 0..150 degrees.
                int parent = skeleton.GetBoneParent(bone);
                int child = skeleton.GetBoneChildren(bone).First(c => skeleton.GetBoneName(c).Contains("Foot") ||
                    skeleton.GetBoneName(c).Contains("HandSocket"));
                Transform3D p = skeleton.GetBoneGlobalPose(parent);
                Vector3 lower = (skeleton.GetBoneGlobalPose(child).Origin - skeleton.GetBoneGlobalPose(bone).Origin).Normalized();
                Basis restBasis = p.Basis * skeleton.GetBoneRest(bone).Basis;
                Vector3 lateral = restBasis.X.Normalized();
                Vector3 restLower = (restBasis * skeleton.GetBonePosePosition(child)).Normalized();
                float restLateral = restLower.Dot(lateral);
                float lowerLateral = lower.Dot(lateral);
                Vector3 lowerInPlane = lower - lowerLateral * lateral;
                Vector3 restInPlane = restLower - restLateral * lateral;
                float relativeFlex = Mathf.RadToDeg(Mathf.Atan2(
                    restInPlane.Cross(lowerInPlane).Dot(lateral), restInPlane.Dot(lowerInPlane)));
                float restFlex = entry.HingeSign > 0f ? limit.XNeg : limit.XPos;
                float flex = restFlex + entry.HingeSign * relativeFlex;
                float off = Mathf.Abs(Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(lowerLateral, -1f, 1f)) -
                    Mathf.Asin(Mathf.Clamp(restLateral, -1f, 1f))));
                bool knee = entry.Bone.StartsWith("Shin", StringComparison.Ordinal);
                if (knee)
                {
                    stats.KneeMin = Mathf.Min(stats.KneeMin, flex);
                    stats.KneeMax = Mathf.Max(stats.KneeMax, flex);
                }
                else
                {
                    stats.ElbowMin = Mathf.Min(stats.ElbowMin, flex);
                    stats.ElbowMax = Mathf.Max(stats.ElbowMax, flex);
                }

                stats.HingeOffPlane = Mathf.Max(stats.HingeOffPlane, off);
                if (flex < -1.5f || flex > AnatomicalJointLimits.HingeMaxFlexDegrees + 1.5f || off > 2.5f)
                {
                    stats.Fail(FormattableString.Invariant(
                        $"{label}: {entry.Bone} hinge flex {flex:F0}deg, {off:F0}deg off its bend plane (needs 0..150, in plane)"));
                }
            }
        }
    }

    private static void CheckImpactMotion(ContactActor actor)
    {
        actor.Reset();
        Transform3D actorRoot = actor.Root.Transform;
        Vector3 left = actor.Root.Basis.X;
        actor.ApplyContactImpulse(left, speed: 7f);
        actor.AdvanceAnimation(0.10);
        Transform3D hit = actor.ContactVisualTransform;
        Vector3 hips = Vector3.Up * (actor.Height * 0.48f);
        Require((hit * hips - hips).X > 0.10f && hit.Basis.Y.X > 0.15f,
            "A lateral tackle impulse must push and tip the visual body in the hit direction.");
        Require(actor.Root.Transform == actorRoot, "The physical reaction cannot move the committed actor root.");

        actor.SetPaused(true);
        actor.AdvanceAnimation(0.10);
        Require(actor.ContactVisualTransform == hit, "The impact pose freezes with the client paused.");
        actor.SetPaused(false);
        for (int frame = 0; frame < 48; frame++)
        {
            actor.AdvanceAnimation(1.0 / 60.0);
        }

        Require(actor.ContactVisualTransform.IsEqualApprox(Transform3D.Identity),
            "The body springs back to its authored pose without holding a visual displacement.");
        actor.Reset();
    }

    private static void CheckContinuousLocomotion(ContactActor actor)
    {
        const int sampleRate = 120;
        const double stepSeconds = 1.0 / 60;
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        var model = actor.Root.GetNode<Node3D>("ContactMotion").GetChildren().OfType<Node3D>()
            .Single(node => node.IsAncestorOf(player));
        Vector3 restRotation = model.Rotation;

        foreach (int fps in new[] { 30, 60, 120 })
        {
            // Up to a shuffle he keeps his shoulders where they were; faster than that his feet cross over and he runs.
            CheckTurn(fps, direction: 1, "StrafeLeft", speed: 2f);
            CheckTurn(fps, direction: -1, "StrafeRight", speed: 2f);
            CheckTurn(fps, direction: 1, strafe: null, speed: 5f);
            CheckTurn(fps, direction: -1, strafe: null, speed: 5f);
        }

        actor.Reset();
        GD.Print("OPENGRIDIRON_CONTINUOUS_LOCOMOTION_OK fps=30,60,120");

        void CheckTurn(int fps, int direction, string? strafe, float speed)
        {
            actor.Reset();
            PlayerSnapshot previous = PoseAt(0, direction, speed);
            actor.UpdateMotion(PracticeMotion.From(previous, previous, stepSeconds, LocomotionProfiles.WideReceiver),
                snap: true);
            string? running = actor.PlayingClip;
            bool sawStrafe = false;
            bool banked = false;

            for (int sample = 1; sample <= sampleRate * 2; sample++)
            {
                if (sample % 2 == 0)
                {
                    PlayerSnapshot current = PoseAt(sample, direction, speed);
                    PracticeMotion motion = PracticeMotion.From(previous, current, stepSeconds, LocomotionProfiles.WideReceiver);
                    string? before = actor.PlayingClip;
                    double phase = player.CurrentAnimationPosition / player.CurrentAnimationLength;
                    actor.UpdateMotion(motion, snap: false);
                    Require(actor.PlayingClip == running || actor.PlayingClip == strafe,
                        $"A moving turn should keep a moving gait, not {actor.PlayingClip}.");
                    if (actor.PlayingClip != before)
                    {
                        double nextPhase = player.CurrentAnimationPosition / player.CurrentAnimationLength;
                        Require(phase > 0.05 && Math.Abs(nextPhase - phase) < 1e-5,
                            "A direction change should preserve the active foot phase.");
                        sawStrafe = true;
                    }

                    previous = current;
                }

                if (sample % (sampleRate / fps) == 0)
                {
                    actor.AdvanceAnimation(1.0 / fps);
                    player.Advance(1.0 / fps);
                    banked |= (model.Rotation.Z - restRotation.Z) * direction < -0.04f;
                }
            }

            Require(sawStrafe == strafe is not null, $"A turn at {speed} m/s should {(strafe is null ? "stay a run" : "become " + strafe)} at {fps} FPS.");
            Require(banked || speed < 3f, $"The turn should bank at {fps} FPS.");
            Require(model.Rotation.DistanceTo(restRotation) < 0.002f, "Lean should settle once the turn ends.");

            PlayerSnapshot stopped = new(previous.EntityId, previous.PlayerId, previous.TeamId,
                previous.PositionMeters, NumVector3.Zero, previous.HeadingRadians);
            actor.UpdateMotion(PracticeMotion.From(previous, stopped, stepSeconds, LocomotionProfiles.WideReceiver),
                snap: false);
            Require(actor.PlayingClip == "Idle", "The actor should enter idle when it actually stops.");
            actor.PlayTackle(dive: false);
            actor.UpdateMotion(PracticeMotion.From(previous, previous, stepSeconds, LocomotionProfiles.WideReceiver),
                snap: false);
            Require(actor.PlayingClip == ContactAnimationPlan.TackleWrap, "Contact events still take precedence.");
        }

        PlayerSnapshot PoseAt(int sample, int direction, float speed)
        {
            float angle = Mathf.Clamp((sample - 20) / (float)sampleRate * 1.35f, 0, 1.4f);
            float heading = Math.Min(angle * 0.5f, 0.4f);
            var velocity = new NumVector3(speed * Mathf.Cos(angle), direction * speed * Mathf.Sin(angle), 0);
            return new PlayerSnapshot(new EntityId(actor.PlayerId.Value), actor.PlayerId, new TeamId(1),
                NumVector3.Zero, velocity, direction * heading);
        }
    }

    private static void CheckGaitBlend(ContactActor actor)
    {
        const double stepSeconds = 1.0 / 60;
        var skeleton = (Skeleton3D)actor.Root.FindChildren("*", "Skeleton3D", owned: false).Single();
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        var blend = skeleton.GetNode<GaitBlendModifier>("GaitBlend");
        Require(skeleton.GetChild(0) == blend, "The gait blend must run before body polish, foot plant and hands.");

        // 1. Cadence follows speed without the jumps of switching between fixed-stride loops.
        actor.Reset();
        float previousCadence = 0;
        float worstJump = 0;
        for (float speed = 1.0f; speed <= 9.0f; speed += 0.05f)
        {
            actor.UpdateMotion(new PracticeMotion(speed, 0, 1, 0, 8.5f, Vector2.Zero), snap: false);
            Require(LocomotionPlayback.IsForwardGait(actor.PlayingClip), $"{speed:F2} m/s should run a forward gait.");
            float cadence = player.SpeedScale / (float)player.CurrentAnimationLength;
            if (previousCadence > 0)
            {
                worstJump = MathF.Max(worstJump, MathF.Abs(cadence - previousCadence));
                Require(cadence >= previousCadence - 0.0001f, $"Cadence should not fall as speed rises ({speed:F2} m/s).");
            }

            previousCadence = cadence;
        }

        // Switching between fixed-stride loops used to jump about 0.6 strides per second at 2.5 m/s.
        Require(worstJump < 0.045f, $"Stride cadence should change smoothly with speed (worst step {worstJump:F3} Hz).");

        // 2. A fast weave swings the facing ahead of the travel; the runner carves instead of shuffling.
        actor.Reset();
        PlayerSnapshot previous = Weave(0);
        actor.UpdateMotion(PracticeMotion.From(previous, previous, stepSeconds, LocomotionProfiles.WideReceiver), snap: true);
        float largestGap = 0;
        float largestWarp = 0;
        for (int tick = 1; tick <= 240; tick++)
        {
            PlayerSnapshot current = Weave(tick);
            PracticeMotion motion = PracticeMotion.From(previous, current, stepSeconds, LocomotionProfiles.WideReceiver);
            actor.UpdateMotion(motion, snap: false);
            player.Advance(stepSeconds);
            blend._ProcessModificationWithDelta(stepSeconds);
            largestGap = MathF.Max(largestGap, MathF.Abs(MathF.Atan2(motion.LateralShare, motion.ForwardShare)));
            largestWarp = MathF.Max(largestWarp, MathF.Abs(blend.WarpRadians));
            Require(LocomotionPlayback.IsForwardGait(actor.PlayingClip),
                $"A 5 m/s weave should stay a run (tick {tick} played {actor.PlayingClip}).");
            previous = current;
        }

        // Per-frame cost of the blend for one rig (22 rigs share a frame in an exhibition play).
        var timer = System.Diagnostics.Stopwatch.StartNew();
        const int timedFrames = 2000;
        for (int frame = 0; frame < timedFrames; frame++)
        {
            blend._ProcessModificationWithDelta(stepSeconds);
        }

        double blendMicroseconds = timer.Elapsed.TotalMilliseconds * 1000 / timedFrames;
        Require(largestGap > 0.85f && largestWarp > 0.5f,
            $"The weave fixture should open the facing gap and turn the hips (gap {largestGap:F2}, warp {largestWarp:F2}).");

        // 3. The hips follow the travel: a planted cleat moves back along the velocity, not along the facing.
        actor.Reset();
        float offset = 0.55f;
        var crab = new PlayerSnapshot(new EntityId(actor.PlayerId.Value), actor.PlayerId, new TeamId(1),
            NumVector3.Zero, new NumVector3(5 * MathF.Cos(offset), 5 * MathF.Sin(offset), 0), 0);
        PracticeMotion steady = PracticeMotion.From(crab, crab, stepSeconds, LocomotionProfiles.WideReceiver);
        actor.UpdateMotion(steady, snap: true);
        for (int frame = 0; frame < 60; frame++)
        {
            actor.UpdateMotion(steady, snap: false);
            player.Advance(stepSeconds);
            blend._ProcessModificationWithDelta(stepSeconds);
        }

        int foot = skeleton.FindBone("Foot.L");
        Vector3 Ankle(double phase)
        {
            player.Seek(phase * player.CurrentAnimationLength, update: true);
            blend._ProcessModificationWithDelta(0);
            return skeleton.GetBoneGlobalPose(foot).Origin;
        }

        Vector3 slide = Ankle(0.04) - Ankle(0.20);
        // Skeleton space faces +Z with model-left on +X, matching PracticeMotion's left share.
        float slideAngle = MathF.Atan2(slide.X, slide.Z);
        Require(MathF.Abs(slideAngle - offset) < 0.12f,
            $"A planted cleat should slide back along the travel ({slideAngle:F2} rad vs {offset:F2}).");

        // 4. A reversal from a run plants into the authored brake, then hands back to the gaits.
        actor.Reset();
        previous = Reversal(0);
        actor.UpdateMotion(PracticeMotion.From(previous, previous, stepSeconds, LocomotionProfiles.WideReceiver), snap: true);
        bool planted = false;
        string? final = null;
        for (int tick = 1; tick <= 150; tick++)
        {
            PlayerSnapshot current = Reversal(tick);
            actor.UpdateMotion(PracticeMotion.From(previous, current, stepSeconds, LocomotionProfiles.WideReceiver),
                snap: false);
            player.Advance(stepSeconds);
            planted |= actor.PlayingClip == "Brake";
            Require(actor.PlayingClip is not ("StrafeLeft" or "StrafeRight" or "Backpedal"),
                $"A reversal should not flicker through shuffles (tick {tick} played {actor.PlayingClip}).");
            final = actor.PlayingClip;
            previous = current;
        }

        Require(planted && LocomotionPlayback.IsForwardGait(final),
            $"A reversal should plant and drive off in a forward gait (planted={planted}, final={final}).");
        actor.Reset();
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_GAIT_BLEND_OK cadence_step_hz={worstJump:F3} weave_gap_rad={largestGap:F2} warp_rad={largestWarp:F2} slide_error_rad={MathF.Abs(slideAngle - offset):F3} blend_us_per_rig={blendMicroseconds:F1}"));

        PlayerSnapshot Weave(int tick)
        {
            // The facing leads the travel by a second through a two-second weave, as the sim does at speed.
            double t = tick * stepSeconds;
            double heading = 1.0 * Math.Sin(Math.PI * t);
            double travel = 1.0 * Math.Sin(Math.PI * t - 1.0);
            return new PlayerSnapshot(new EntityId(actor.PlayerId.Value), actor.PlayerId, new TeamId(1), NumVector3.Zero,
                new NumVector3(5 * (float)Math.Cos(travel), 5 * (float)Math.Sin(travel), 0), heading);
        }

        PlayerSnapshot Reversal(int tick)
        {
            // Brake straight at 7.5 m/s^2 from 6 m/s while the facing spins 180 degrees, then drive back.
            double t = tick * stepSeconds;
            double velocity = t < 0.8 ? 6 - 7.5 * t : -Math.Min(6, 6.2 * (t - 0.8));
            double heading = Math.Min(3.1, Math.Max(0, (t - 0.1) * 5.5));
            return new PlayerSnapshot(new EntityId(actor.PlayerId.Value), actor.PlayerId, new TeamId(1), NumVector3.Zero,
                new NumVector3((float)velocity, 0, 0), heading);
        }
    }

    private static void CheckFootPlant(ContactActor actor)
    {
        var skeleton = (Skeleton3D)actor.Root.FindChildren("*", "Skeleton3D", owned: false).Single();
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        var plant = skeleton.GetNode<FootPlantModifier>("FootPlant");
        int foot = skeleton.FindBone("Foot.L");
        Basis restFoot = skeleton.GetBoneGlobalRest(foot).Basis.Inverse();
        Vector3 start = actor.Root.Position;
        Basis facing = actor.Root.Basis;
        actor.UpdateMotion(new PracticeMotion(5, 0, 1, 0, 8, Vector2.Zero), snap: true);

        Vector3 baseline = Vector3.Zero;
        Vector3 planted = Vector3.Zero;
        float rawTravel = 0;
        float plantedTravel = 0;
        const double phaseStep = 0.017;
        float stepDistance = (float)(5 * phaseStep * player.CurrentAnimationLength / player.SpeedScale);
        for (int sample = 0; sample < 10; sample++)
        {
            double phase = 0.06 + sample * phaseStep;
            player.Seek(phase * player.CurrentAnimationLength, update: true);
            actor.Root.Position = start + facing * new Vector3(sample * 0.009f, 0, sample * stepDistance);
            Vector3 raw = Cleat();
            plant._ProcessModificationWithDelta(1.0 / 60);
            Vector3 stabilized = Cleat();
            // The sole comes down on the fourth; from there the forefoot stud is what may not travel. The ankle rolls over it.
            if (sample <= 3)
            {
                baseline = raw;
                planted = stabilized;
            }

            rawTravel = Mathf.Max(rawTravel, new Vector2(raw.X - baseline.X, raw.Z - baseline.Z).Length());
            plantedTravel = Mathf.Max(plantedTravel,
                new Vector2(stabilized.X - planted.X, stabilized.Z - planted.Z).Length());
        }

        Require(rawTravel > 0.05f && plantedTravel < rawTravel * 0.5f,
            $"A planted cleat should travel less than half as far as the uncorrected foot. Raw={rawTravel}, planted={plantedTravel}.");
        actor.PlayTackle(dive: false);
        Require(!plant.Active, "A tackle should take over the legs from the foot plant.");
        actor.Root.Position = start;
        actor.Reset();
        GD.Print(FormattableString.Invariant($"OPENGRIDIRON_FOOT_PLANT_OK raw_m={rawTravel:F3} planted_m={plantedTravel:F3}"));

        Vector3 Cleat()
        {
            Transform3D pose = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(foot);
            return pose.Origin + pose.Basis * restFoot * FootPlantModifier.ToeStud;
        }
    }

    private static void CheckBallGrip(PassingBallVisual football, ContactActor actor)
    {
        const double step = 1.0 / 60;
        var hands = actor.Hands ?? throw new InvalidOperationException("Expected the PracticeHumanoid hand sockets.");
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        actor.Reset();
        player.Advance(0.1);
        Vector3 proxy = actor.Root.GlobalPosition + Vector3.Up * (actor.Height * 0.58f) +
            actor.Root.GlobalBasis * new Vector3(-0.16f, 0, 0.20f);
        var possessed = BallAt(BallPhase.Possessed, actor.PlayerId, proxy, 1);
        football.Reset();
        football.Update(possessed, possessed, new SimulationTick(1), 1, step, hands, "Idle", actor.Height);
        Evaluate();
        float oldCarryGap = proxy.DistanceTo(hands.HeldBallPose().Origin);
        Require(football.Root.GlobalPosition.DistanceTo(hands.Palm(right: true)) < 0.065f,
            "A carried ball should stay against the throwing palm.");
        Require(oldCarryGap > 0.04f, "The carry fixture should separate the skeletal grip from the body proxy.");

        var preparing = BallAt(BallPhase.Preparing, actor.PlayerId, proxy, 2);
        Vector3 releasePoint = proxy + Vector3.Up * (actor.Height * 0.24f);
        float launchGap = 0;
        (PassStyle Style, string? MovingClip)[] throws =
        [
            (PassStyle.Touch, null), (PassStyle.Bullet, null), (PassStyle.Lob, null),
            (PassStyle.Touch, PassAnimationPlan.RunLeft), (PassStyle.Bullet, PassAnimationPlan.RunRight)
        ];
        foreach ((PassStyle style, string? movingClip) in throws)
        {
            actor.Reset();
            football.Reset();
            string clip = movingClip ?? PassAnimationPlan.Clip(style);
            float marker = PassAnimationPlan.ReleaseSeconds(clip);
            actor.PrepareThrow(0.35f, style, movingClip);
            Require(actor.PlayingClip == clip, $"{clip} plays its authored windup.");
            player.Advance(0);
            player.Advance(0.28);
            actor.ReleaseThrow(style); // The windup owns the clip even when the QB slows before release.
            player.Advance(0);
            Require(actor.PlayingClip == clip && Math.Abs(player.CurrentAnimationPosition - marker) < 0.001,
                $"{clip} reaches its release marker on the committed release.");
            football.Update(possessed, preparing, new SimulationTick(2), 1, step, hands, clip, actor.Height);
            Evaluate();
            float gap = football.Root.GlobalPosition.DistanceTo(releasePoint);
            Require(gap < 0.09f, $"{clip} should bring the ball to the release point. Gap={gap}.");
            int shoulder = hands.Skeleton.FindBone("UpperArm.R");
            Vector3 shoulderWorld = hands.Skeleton.ToGlobal(hands.Skeleton.GetBoneGlobalPose(shoulder).Origin);
            float palmLead = (hands.Palm(right: true) - shoulderWorld).Dot(actor.Root.GlobalBasis.Z);
            Require(palmLead > 0.08f, $"The release fit keeps {clip}'s palm ahead of the shoulder. Lead={palmLead}.");
            launchGap = Math.Max(launchGap, gap);
        }

        Vector3 firstFlight = releasePoint + actor.Root.GlobalBasis.Z * 0.26f;
        var released = BallAt(BallPhase.InFlight, null, firstFlight, 3, releasePoint);
        football.Update(preparing, released, new SimulationTick(3), 0.5f, step, null, null, 0);
        Evaluate();
        Require(football.Root.GlobalPosition.DistanceTo(releasePoint.Lerp(firstFlight, 0.5f)) < 0.001f,
            "The first flight frame should interpolate from the authoritative launch point.");

        actor.Reset();
        football.Reset();
        actor.PlayCarrierMove(ContactActionKind.Spin, -1, Vector3.Left);
        player.Advance(0);
        player.Advance(0.06);
        player.Seek(0.01, update: true);
        football.Update(possessed, possessed, new SimulationTick(4), 1, step, hands, actor.PlayingClip, actor.Height);
        Evaluate();
        Vector3 initialAxis = HeldAxis();
        player.Seek(0.25, update: true);
        Evaluate();
        Vector3 spinAxis = HeldAxis();
        int wrist = hands.Skeleton.FindBone("HandSocket.R");
        Vector3 forearm = (hands.Skeleton.GlobalTransform * hands.Skeleton.GetBoneGlobalPose(wrist)).Basis.Y.Normalized();
        float match = spinAxis.Dot(forearm);
        float turn = spinAxis.Dot(initialAxis);
        float palmGap = football.Root.GlobalPosition.DistanceTo(hands.Palm(right: true));
        Require(match > 0.999f && turn < 0.95f && palmGap < 0.065f,
            $"The secured ball turns with the carrier's forearm during a spin. Axis={match} turn={turn} gap={palmGap}.");

        actor.Reset();
        actor.PlayCatch(actor.Height * 0.73f);
        player.Advance(0);
        player.Advance(0.12);
        player.Seek(0.37, update: true);
        Vector3 authoredCatch = hands.Palm(right: true).Lerp(hands.Palm(right: false), 0.5f);
        Vector3 arrival = authoredCatch + actor.Root.GlobalBasis.X * 0.11f + Vector3.Up * 0.05f;
        var incoming = BallAt(BallPhase.InFlight, null, arrival, 4);
        var secured = BallAt(BallPhase.Possessed, actor.PlayerId, proxy, 5);
        football.Update(released, incoming, new SimulationTick(4), 1, step, null, null, 0);
        football.Update(incoming, secured, new SimulationTick(5), 1, step, hands, "CatchRun", actor.Height);
        Evaluate();
        float catchGap = football.Root.GlobalPosition.DistanceTo(arrival);
        Require(catchGap < 0.06f && catchGap < authoredCatch.DistanceTo(arrival),
            $"The catcher should gather the ball where it arrived. Gap={catchGap}.");
        Require(football.Root.GlobalPosition.DistanceTo(hands.Palm(right: true).Lerp(hands.Palm(right: false), 0.5f)) < 0.01f,
            "A secured catch should draw the ball between the two palms.");

        actor.ToggleModel();
        football.Update(secured, secured, new SimulationTick(6), 1, step, actor.Hands, "CatchRun", actor.Height);
        Require(football.Root.GlobalPosition.DistanceTo(proxy) < 0.001f,
            "The capsule view should keep the snapshot ball.");
        actor.ToggleModel();
        football.Reset();
        actor.Reset();
        GD.Print(FormattableString.Invariant($"OPENGRIDIRON_BALL_GRIP_OK body_proxy_gap_m={oldCarryGap:F3} launch_gap_m={launchGap:F3} catch_gap_m={catchGap:F3}"));

        void Evaluate()
        {
            hands._ProcessModificationWithDelta(step);
            hands.Skeleton.EmitSignal(Skeleton3D.SignalName.SkeletonUpdated);
        }

        Vector3 HeldAxis() => (football.Root.GlobalBasis * new Basis(PassingVisualMath.BallCorrection)).Z.Normalized();

        static PassingSnapshot BallAt(BallPhase phase, PlayerId? owner, Vector3 point, long tick, Vector3 release = default) =>
            new(new BallSnapshot(new FootballId(1), phase, owner, ToSimulation(point), NumVector3.Zero,
                System.Numerics.Quaternion.Identity, NumVector3.Zero), new SimulationTick(tick),
                default(PassDiagnostics) with { ReleasePositionMeters = ToSimulation(release) });

        static NumVector3 ToSimulation(Vector3 point) => new(point.X, -point.Z, point.Y);
    }

    /// <summary>
    /// Position stances, special-teams stances and actions, and dead-ball score reactions on the real rig. Each is a
    /// cosmetic clip choice: the actor root never moves.
    /// </summary>
    private static void CheckPresentationActions(ContactActor actor)
    {
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        Transform3D root = actor.Root.Transform;
        string role = actor.RoleLabel;
        int jersey = actor.JerseyNumber;
        var open = new PlayerContactSnapshot(actor.PlayerId, ContactStatus.Open, 1);
        (string Role, string Clip)[] stances =
        [
            ("WR", ContactAnimationPlan.ReceiverStance), ("RB", ContactAnimationPlan.BackStance),
            ("TE", ContactAnimationPlan.TightEndStance), ("FB", ContactAnimationPlan.TightEndStance),
            ("LB", ContactAnimationPlan.LinebackerStance), ("CB", ContactAnimationPlan.CornerbackStance),
            ("S", ContactAnimationPlan.SafetyStance), ("QB", "PreSnap")
        ];
        foreach ((string label, string clip) in stances)
        {
            actor.Reset();
            actor.SetJerseyNumber(jersey, roleLabel: label);
            actor.ApplyState(open, false, false, null, false, false, 0, preSnapReady: true);
            actor.UpdateMotion(default, snap: false);
            Require(actor.PlayingClip == clip, $"A lined-up {label} sets in {clip}, not {actor.PlayingClip}.");
        }

        actor.ApplyState(open, false, false, null, false, false, 2.5f, preSnapReady: true);
        actor.UpdateMotion(default, snap: false);
        Require(actor.PlayingClip != "PreSnap", "A moving player leaves the pre-snap stance.");

        // The holder's kneel outranks the position stance; the holder catches and spots the snap, then stays down.
        actor.Reset();
        actor.SetSpecialStance(ContactAnimationPlan.HolderKneel);
        actor.ApplyState(open, false, false, null, false, false, 0, preSnapReady: true);
        actor.UpdateMotion(default, snap: false);
        Require(actor.PlayingClip == ContactAnimationPlan.HolderKneel, "A special stance outranks the position stance.");
        actor.PlaySpecialTeamsAction(ContactAnimationPlan.HolderPlace);
        actor.UpdateMotion(default, snap: false);
        Require(actor.PlayingClip == ContactAnimationPlan.HolderPlace, "The hold plays through the snap.");
        player.Advance(player.CurrentAnimationLength + 0.1);
        actor.AdvanceAnimation(1.0 / 60);
        Require(actor.PlayingClip == ContactAnimationPlan.HolderKneel, "After the hold the holder stays on one knee.");
        actor.PlaySpecialTeamsAction(ContactAnimationPlan.LongSnap, ExhibitionKickPresentation.LongSnapLeadSeconds);
        Require(actor.PlayingClip == ContactAnimationPlan.LongSnap, "The long snap plays on request.");
        actor.Reset();
        Require(actor.SpecialStance is null, "A reset clears the special-teams stance.");

        // Score reactions: the scorer at once, teammates and opponents a stable fraction of a second later.
        (bool Scorer, bool Team, string Clip)[] reactions =
        [
            (true, true, ContactAnimationPlan.CelebrateScore), (false, true, ContactAnimationPlan.CelebrateTeam),
            (false, false, ContactAnimationPlan.Dejected)
        ];
        foreach ((bool scorer, bool team, string clip) in reactions)
        {
            actor.Reset();
            Require(actor.QueueScoreReaction(scorer, team) == clip, $"The score reaction selects {clip}.");
            actor.AdvanceAnimation(0.4);
            actor.ApplyState(open, false, scorer, null, false, false, 0);
            actor.UpdateMotion(default, snap: false);
            Require(actor.PlayingClip == clip && actor.PendingReaction is null, $"{clip} plays after its delay.");
            actor.AdvanceAnimation(0.5);
            actor.UpdateMotion(default, snap: false);
            Require(actor.PlayingClip == clip, $"{clip} is not interrupted by the dead-ball state.");
        }

        actor.Reset();
        actor.ApplyState(new PlayerContactSnapshot(actor.PlayerId, ContactStatus.Downed, 0), false, false, null,
            false, false, 0);
        Require(actor.QueueScoreReaction(true, true) is null, "A downed player does not celebrate from the turf.");
        actor.Reset();
        actor.SetJerseyNumber(jersey, roleLabel: role);
        Require(actor.Root.Transform == root, "Stances, specialist actions and reactions leave the actor root unchanged.");
        GD.Print("OPENGRIDIRON_PRESENTATION_ACTIONS_OK stances=8 special=3 reactions=3");
    }

    /// <summary>
    /// Blend and timing continuity of the action pass: the windup meets the committed release tick without a seek
    /// pop and under the speed cap, the throwing palm never jumps between 60 Hz samples, the passer's pocket hold
    /// eases to the tuck without moving the ball by more than a few centimetres a frame, a pass in flight starts
    /// the reach so its hands-on-ball marker lands on arrival, and a dive that lands without a finish gets up.
    /// </summary>
    private static void CheckAnimationBlends(PassingBallVisual football, ContactActor actor)
    {
        const double step = 1.0 / 60;
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        PlayerHands hands = actor.Hands ?? throw new InvalidOperationException("Expected the PracticeHumanoid hands.");
        Transform3D root = actor.Root.Transform;

        float worstMarkerGap = 0;
        float worstPalmStep = 0;
        float worstPalmJerk = 0;
        string worstAt = string.Empty;
        foreach (string clip in new[] { PassAnimationPlan.Touch, PassAnimationPlan.Bullet, PassAnimationPlan.Lob,
                     PassAnimationPlan.RunLeft, PassAnimationPlan.RunRight })
        {
            foreach (int windowTicks in new[] { 10, 15, 21, 29 })
            {
                float window = windowTicks / 60f;
                (float seek, float scale) = PassAnimationPlan.Windup(clip, window);
                Require(scale <= PassAnimationPlan.MaximumWindupScale + 1e-4f,
                    $"{clip} windup over {window:F3} s plays at {scale:F2}x, above the cap.");
                Require(seek == 0 || window * PassAnimationPlan.MaximumWindupScale < PassAnimationPlan.ReleaseSeconds(clip),
                    $"{clip} only skips the gather when the window is too short to play it.");
                PassStyle style = clip switch
                {
                    PassAnimationPlan.Bullet => PassStyle.Bullet,
                    PassAnimationPlan.Lob => PassStyle.Lob,
                    _ => PassStyle.Touch
                };
                string? moving = clip is PassAnimationPlan.RunLeft or PassAnimationPlan.RunRight ? clip : null;
                actor.Reset();
                player.Advance(0.2);
                actor.PrepareThrow(window, style, moving);
                Require(actor.PlayingClip == clip, $"{clip} starts its windup on PassPreparing.");
                player.Advance(0);
                var palms = new List<Vector3>();
                for (int tick = 0; tick < windowTicks + 24; tick++)
                {
                    if (tick == windowTicks)
                    {
                        float before = (float)player.CurrentAnimationPosition;
                        worstMarkerGap = MathF.Max(worstMarkerGap, MathF.Abs(before - PassAnimationPlan.ReleaseSeconds(clip)));
                        actor.ReleaseThrow(style, moving);
                    }

                    player.Advance(step);
                    actor.AdvanceAnimation(step);
                    // The first 0.1 s is the crossfade from whatever the passer was doing; measure after it.
                    if (tick >= 6)
                    {
                        palms.Add(hands.Palm(right: true));
                    }
                }

                for (int i = 2; i < palms.Count; i++)
                {
                    float stepLength = palms[i].DistanceTo(palms[i - 1]);
                    float jerk = (palms[i] - 2 * palms[i - 1] + palms[i - 2]).Length();
                    if (jerk > worstPalmJerk)
                    {
                        worstAt = FormattableString.Invariant($"{clip} window={windowTicks} sample={i + 6}");
                    }

                    worstPalmStep = MathF.Max(worstPalmStep, stepLength);
                    worstPalmJerk = MathF.Max(worstPalmJerk, jerk);
                }
            }
        }

        // One tick of animation at the cap, so the release lands on the committed tick without a visible seek.
        Require(worstMarkerGap <= step * PassAnimationPlan.MaximumWindupScale + 1e-3,
            $"The windup reaches its release marker on the release tick. Gap={worstMarkerGap:F3} s.");
        // A seek or lost crossfade shows as a one-tick spike in the palm's second difference. The authored
        // cock-to-accelerate turnaround stays below the bound; replaying the old clamp's 0.12 s seek at release
        // proves the bound flags a pop.
        const float popBound = 0.13f;
        Require(worstPalmStep < 0.2f && worstPalmJerk < popBound,
            $"The throwing palm moves continuously at 60 Hz. Step={worstPalmStep:F3} m, second difference={worstPalmJerk:F3} m at {worstAt}.");
        actor.Reset();
        player.Advance(0.2);
        actor.PrepareThrow(10 / 60f, PassStyle.Touch);
        player.Advance(0);
        var popped = new List<Vector3>();
        for (int tick = 0; tick < 14; tick++)
        {
            if (tick == 10)
            {
                player.Seek(player.CurrentAnimationPosition + 0.12, update: true);
            }

            player.Advance(step);
            popped.Add(hands.Palm(right: true));
        }

        float popJerk = 0;
        for (int i = 8; i < popped.Count; i++)
        {
            popJerk = MathF.Max(popJerk, (popped[i] - 2 * popped[i - 1] + popped[i - 2]).Length());
        }

        Require(popJerk > popBound, $"The continuity bound flags a 0.12 s seek at release. Second difference={popJerk:F3} m.");

        // Pocket hold: the passer's two hands close on the ball, and it eases into the one-hand tuck without a pop.
        bool wasPasser = hands.Passer;
        hands.Passer = true;
        actor.Reset();
        Vector3 proxy = actor.Root.GlobalPosition + Vector3.Up * (actor.Height * 0.58f) +
            actor.Root.GlobalBasis * new Vector3(-0.16f, 0, 0.20f);
        var held = new PassingSnapshot(new BallSnapshot(new FootballId(1), BallPhase.Possessed, actor.PlayerId,
                new NumVector3(proxy.X, -proxy.Z, proxy.Y), NumVector3.Zero, System.Numerics.Quaternion.Identity,
                NumVector3.Zero), new SimulationTick(1), default);
        football.Reset();
        float pocketGap = 0;
        float worstBallStep = 0;
        Vector3? ball = null;
        for (int frame = 0; frame < 48; frame++)
        {
            string clip = frame < 24 ? "Idle" : "Run";
            player.Advance(step);
            football.Update(held, held, new SimulationTick(1), 1, step, hands, clip, actor.Height);
            hands._ProcessModificationWithDelta(step);
            hands.Skeleton.EmitSignal(Skeleton3D.SignalName.SkeletonUpdated);
            Vector3 now = football.Root.GlobalPosition;
            if (ball is { } last && frame > 1)
            {
                worstBallStep = MathF.Max(worstBallStep, now.DistanceTo(last));
            }

            ball = now;
            if (frame == 23)
            {
                Require(hands.PocketWeight > 0.99f, "The passer settles into the pocket hold within 0.4 s.");
                pocketGap = now.DistanceTo(hands.PocketBall());
                float palms = hands.Palm(right: true).DistanceTo(hands.Palm(right: false));
                Require(pocketGap < 0.07f && palms < 0.24f,
                    $"Both palms hold the ball at the chest. Ball gap={pocketGap:F3} m, palms {palms:F3} m apart.");
            }
        }

        Require(hands.PocketWeight < 0.01f, "Running tucks the ball into the one-hand carry.");
        Require(worstBallStep < 0.045f, $"Pocket and tuck hold ease into each other. Ball step={worstBallStep:F3} m.");
        hands.Passer = wasPasser;
        football.Reset();

        // A pass in flight starts the reach early; the catch event then keeps the running clip.
        actor.Reset();
        Require(!actor.AnticipateCatch(0.6f, 1.2f), "A reach does not start before its lead time.");
        Require(actor.AnticipateCatch(0.25f, 1.2f) && actor.PlayingClip == "CatchRun", "A chest-high pass starts CatchRun.");
        player.Advance(0);
        for (int tick = 0; tick < 15; tick++)
        {
            player.Advance(step);
            actor.AdvanceAnimation(step);
        }

        float reachGap = MathF.Abs((float)player.CurrentAnimationPosition - ContactAnimationPlan.CatchRunContactSeconds);
        actor.PlayCatch(1.2f);
        Require(reachGap < 0.02f && MathF.Abs((float)player.CurrentAnimationPosition - ContactAnimationPlan.CatchRunContactSeconds) < 0.02f,
            $"The anticipated reach meets the ball on arrival and the catch keeps it. Gap={reachGap:F3} s.");
        var receiver = new PlayerSnapshot(new EntityId(9), new PlayerId(9), new TeamId(1), new NumVector3(10, 0, 0),
            new NumVector3(4, 0, 0), 0);
        var flight = new BallSnapshot(new FootballId(1), BallPhase.InFlight, null, new NumVector3(0, 0, 1.6f),
            new NumVector3(16, 0, 4f), System.Numerics.Quaternion.Identity, NumVector3.Zero);
        Require(ContactAnimationPlan.CatchArrival(flight, receiver, 1.85f) is null,
            "A pass still closing at the horizon does not start the reach yet.");
        Require(ContactAnimationPlan.CatchArrival(flight, receiver, 1.85f, horizonSeconds: 1f) is { } arrival &&
                MathF.Abs(arrival.Seconds - 10f / 12f) < 0.034f && arrival.BallHeight is > 1.2f and < 1.8f,
            "The flight estimate meets a receiver running away from the throw at the expected time and height.");

        // A dive that lands without a confirmed finish rises through the get-up, and a recoil cannot stand it up.
        actor.Reset();
        actor.PlayTackle(dive: true, protectFullClip: true);
        player.Advance(0);
        player.Advance(0.45);
        actor.PlayTackleRecoil();
        Require(actor.PlayingClip == ContactAnimationPlan.TackleDive, "A landed dive ignores the stumble recoil.");
        player.Advance(player.CurrentAnimationLength);
        actor.AdvanceAnimation(step);
        Require(actor.PlayingClip == ContactAnimationPlan.GetUp, "An unfinished dive gets up instead of popping upright.");
        Require(LocomotionPlayback.CrossfadeSeconds(ContactAnimationPlan.DefensiveLineStance, "Run") >= 0.3,
            "A hand-down stance rises into the run over a longer crossfade.");
        Require(actor.Root.Transform == root, "The blend checks never move the authoritative root.");
        actor.Reset();
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_ANIMATION_BLENDS_OK release_gap_s={worstMarkerGap:F3} palm_step_m={worstPalmStep:F3} palm_jerk_m={worstPalmJerk:F3} seek_pop_jerk_m={popJerk:F3} pocket_gap_m={pocketGap:F3} hold_step_m={worstBallStep:F3} reach_gap_s={reachGap:F3}"));
    }

    /// <summary>
    /// High-and-tight carry across the run cycle, cuts, the brake plant and contact protect poses: the ball stays at
    /// the same place against the ribs relative to the chest, is locked along the carrying forearm with the hand
    /// over its nose, does not sink into the torso, and moves without one-tick jumps.
    /// </summary>
    private static void CheckBallCarry(PassingBallVisual football, ContactActor actor)
    {
        const double step = 1.0 / 60;
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        PlayerHands hands = actor.Hands ?? throw new InvalidOperationException("Expected the PracticeHumanoid hands.");
        Skeleton3D skeleton = hands.Skeleton;
        int chest = skeleton.FindBone("Chest");
        int elbowBone = skeleton.FindBone("Forearm.R");
        int wristBone = skeleton.FindBone("HandSocket.R");
        bool wasPasser = hands.Passer;
        hands.Passer = false;
        actor.Reset();
        football.Reset();
        Vector3 proxy = actor.Root.GlobalPosition + Vector3.Up * (actor.Height * 0.58f);
        var held = new PassingSnapshot(new BallSnapshot(new FootballId(1), BallPhase.Possessed, actor.PlayerId,
                new NumVector3(proxy.X, -proxy.Z, proxy.Y), NumVector3.Zero, System.Numerics.Quaternion.Identity,
                NumVector3.Zero), new SimulationTick(1), default);

        // Ball centre in the chest's rest frame, skeleton units.
        Vector3 ChestLocal(Vector3 world)
        {
            Transform3D pose = skeleton.GetBoneGlobalPose(chest);
            Basis turn = pose.Basis * skeleton.GetBoneGlobalRest(chest).Basis.Inverse();
            return turn.Inverse() * (skeleton.ToLocal(world) - pose.Origin);
        }

        // Distance from the ball surface into the torso, modelled as the rib-height ellipse measured on the mesh
        // (0.16 m half-width, 0.11 m half-depth about a centre 0.04 m ahead of the spine).
        static float Penetration(Vector3 local)
        {
            var flat = new Vector2(local.X / 0.16f, (local.Z - 0.04f) / 0.11f);
            float r = flat.Length();
            float radial = new Vector2(local.X, local.Z - 0.04f).Length();
            float outside = r > 1e-4f ? radial * (1 - 1 / r) : -0.11f;
            return 0.085f - outside;
        }

        string? Animation(string clip) => player.GetAnimationList().FirstOrDefault(name =>
            name == clip || name.EndsWith("/" + clip, StringComparison.Ordinal));

        var locals = new List<Vector3>();
        float worstLock = 0;
        float worstPenetration = float.MinValue;
        float worstNose = 0;
        float worstJerk = 0;
        string worstAt = string.Empty;
        string jerkAt = string.Empty;
        foreach (string clip in new[] { "Walk", "Jog", "Run", "Sprint", "CutLeft", "CutRight", "Brake" })
        {
            if (Animation(clip) is not { } name)
            {
                continue;
            }

            player.Play(name, 0);
            double length = player.CurrentAnimationLength;
            var path = new List<Vector3>();
            int samples = (int)Math.Ceiling(length / step);
            for (int frame = -12; frame < samples; frame++)
            {
                // Twelve settling frames let the tuck ease in before sampling the loop.
                player.Seek(Math.Max(0, frame) * step, update: true);
                football.Update(held, held, new SimulationTick(1), 1, step, hands, clip, actor.Height);
                hands._ProcessModificationWithDelta(step);
                skeleton.EmitSignal(Skeleton3D.SignalName.SkeletonUpdated);
                if (frame < 0)
                {
                    continue;
                }

                Transform3D ball = hands.HeldBallPose();
                Vector3 elbow = skeleton.ToGlobal(skeleton.GetBoneGlobalPose(elbowBone).Origin);
                Vector3 wrist = skeleton.ToGlobal(skeleton.GetBoneGlobalPose(wristBone).Origin);
                Vector3 along = (wrist - elbow).Normalized();
                Vector3 offset = ball.Origin - elbow;
                float lockGap = MathF.Abs((offset - along * offset.Dot(along)).Length() - 0.06f);
                Vector3 local = ChestLocal(ball.Origin);
                float penetration = Penetration(local);
                float nose = hands.Palm(right: true).DistanceTo(ball.Origin + ball.Basis.Z.Normalized() * 0.12f);
                worstLock = MathF.Max(worstLock, lockGap);
                worstNose = MathF.Max(worstNose, nose);
                if (penetration > worstPenetration)
                {
                    worstPenetration = penetration;
                    worstAt = FormattableString.Invariant($"{clip} t={frame * step:F2}");
                }

                locals.Add(local);
                // Relative to the chest: authored plants lurch the whole torso, the ball must not move on it.
                path.Add(ChestLocal(football.Root.GlobalPosition));
            }

            for (int i = 2; i < path.Count; i++)
            {
                float jerk = (path[i] - 2 * path[i - 1] + path[i - 2]).Length();
                if (jerk > worstJerk)
                {
                    worstJerk = jerk;
                    jerkAt = FormattableString.Invariant($"{clip} t={i * step:F2}");
                }
            }
        }

        Require(locals.Count > 0 && hands.TuckWeight > 0.99f, "The running carry settles into the forearm tuck.");
        Vector3 mean = locals.Aggregate(Vector3.Zero, (sum, point) => sum + point) / locals.Count;
        float spread = locals.Max(point => point.DistanceTo(mean));
        Require(mean.X < -0.1f && mean.Z > 0.05f && mean.Y is > 0f and < 0.25f,
            $"The tuck sits at the front of the right ribs below the pec. Chest-local mean={mean}.");
        Require(spread < 0.08f, $"The tucked ball stays put against the chest through runs and cuts. Spread={spread:F3} m.");
        Require(worstLock < 0.02f, $"The ball is locked along the carrying forearm. Gap={worstLock:F3} m.");
        Require(worstNose < 0.1f, $"The hand covers the nose of the ball. Gap={worstNose:F3} m.");
        Require(worstPenetration < 0.035f,
            $"The tucked ball rests against the ribs without sinking in. Penetration={worstPenetration:F3} m at {worstAt}.");
        Require(worstJerk < 0.03f,
            $"The tucked ball moves on the chest without one-tick jumps. Second difference={worstJerk:F3} m at {jerkAt}.");

        // Contact: wrapped or protecting carriers use the authored protect pose; the ball must stay out of the torso.
        float protectPenetration = float.MinValue;
        foreach (string contactClip in new[] { ContactAnimationPlan.CarryProtect, ContactAnimationPlan.Stumble })
        {
            if (Animation(contactClip) is not { } protect)
            {
                continue;
            }

            player.Play(protect, 0);
            for (int frame = 0; frame < 30; frame++)
            {
                player.Seek(frame * player.CurrentAnimationLength / 30, update: true);
                football.Update(held, held, new SimulationTick(1), 1, step, hands, contactClip, actor.Height);
                hands._ProcessModificationWithDelta(step);
                skeleton.EmitSignal(Skeleton3D.SignalName.SkeletonUpdated);
                if (frame >= 12)
                {
                    protectPenetration = MathF.Max(protectPenetration,
                        Penetration(ChestLocal(hands.HeldBallPose().Origin)));
                }
            }
        }

        Require(protectPenetration < 0.035f,
            $"A wrapped carrier covers the tucked ball instead of sinking it into the torso. Penetration={protectPenetration:F3} m.");
        hands.Passer = wasPasser;
        football.Reset();
        actor.Reset();
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_BALL_CARRY_OK samples={locals.Count} chest_mean_m=({mean.X:F3},{mean.Y:F3},{mean.Z:F3}) spread_m={spread:F3} forearm_gap_m={worstLock:F3} nose_gap_m={worstNose:F3} penetration_m={worstPenetration:F3} protect_penetration_m={protectPenetration:F3} jerk_m={worstJerk:F3}"));
    }

    private static void CheckCarrierAnimations(ContactActor actor)
    {
        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        Transform3D root = actor.Root.Transform;
        (ContactActionKind Move, float Side, string Clip)[] moves =
        [
            (ContactActionKind.Juke, -1, ContactAnimationPlan.CarrierJukeLeft),
            (ContactActionKind.Juke, 1, ContactAnimationPlan.CarrierJukeRight),
            (ContactActionKind.Spin, -1, ContactAnimationPlan.CarrierSpinLeft),
            (ContactActionKind.Spin, 1, ContactAnimationPlan.CarrierSpinRight),
            (ContactActionKind.StiffArm, 0, ContactAnimationPlan.CarrierStiffArm),
            (ContactActionKind.Truck, 0, ContactAnimationPlan.CarrierTruck),
            (ContactActionKind.Dive, 0, ContactAnimationPlan.CarrierDive),
            (ContactActionKind.Slide, 0, ContactAnimationPlan.CarrierSlide)
        ];
        foreach ((ContactActionKind move, float side, string clip) in moves)
        {
            actor.Reset();
            actor.PlayCarrierMove(move, side, Vector3.Right);
            Require(actor.PlayingClip == clip, $"The committed carrier move {move} side={side} plays {clip}.");
            player.Advance(0);
            if (move is ContactActionKind.Slide or ContactActionKind.Dive)
            {
                actor.PlayCarrierGiveUp(move);
                actor.ApplyState(new PlayerContactSnapshot(actor.PlayerId, ContactStatus.Downed, 0),
                    false, false, null, false, false, 0);
                Require(actor.PlayingClip == clip, "The downed state lets the authored landing finish.");
                player.Advance(player.CurrentAnimationLength + 0.1);
                actor.AdvanceAnimation(1.0 / 60);
                string downed = move == ContactActionKind.Slide
                    ? ContactAnimationPlan.CarrierSlideDown
                    : ContactAnimationPlan.Grounded;
                Require(actor.PlayingClip == downed, $"The completed {move} transitions to {downed}.");
            }
            else if (move is ContactActionKind.StiffArm or ContactActionKind.Truck)
            {
                actor.PlayBrokenTackle(completedPowerMove: true);
                Require(actor.PlayingClip == clip, "A successful power move keeps its authored follow-through.");
            }

            Require(actor.Root.Transform == root, "Cosmetic carrier moves leave the actor root unchanged.");
        }

        actor.Reset();
        actor.PlayTackle(dive: false, protectFullClip: true, power: true);
        Require(actor.PlayingClip == ContactAnimationPlan.TackleDrive, "A power wrap has its own clip.");
        actor.PlayTackle(dive: true, missed: true);
        Require(actor.PlayingClip == ContactAnimationPlan.TackleMiss, "A missed tackle plays a reach and recovery.");
        actor.Reset();
        GD.Print("OPENGRIDIRON_FOOTBALL_ACTIONS_OK");
    }

    private static void CheckPairedHands(ContactActor attacker, ContactActor target)
    {
        var hands = attacker.Hands ?? throw new InvalidOperationException("Expected a rigged contact attacker.");
        var player = (AnimationPlayer)attacker.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
        Transform3D attackerStart = attacker.Root.Transform;
        Transform3D targetStart = target.Root.Transform;
        attacker.Root.Transform = new Transform3D(Basis.Identity, Vector3.Zero);
        target.Reset();
        float rawTotal = 0;
        float alignedTotal = 0;
        foreach (ContactGrip grip in new[] { ContactGrip.Block, ContactGrip.Wrap, ContactGrip.Dive })
        {
            foreach (float angle in new[] { -0.42f, 0f, 0.42f })
            {
                attacker.Reset();
                target.Root.Position = new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * 0.72f;
                target.Root.Rotation = new Vector3(0, angle + Mathf.Pi, 0);
                if (grip == ContactGrip.Block)
                {
                    attacker.PlayBlockEngage();
                }
                else
                {
                    attacker.PlayTackle(dive: grip == ContactGrip.Dive);
                }

                player.Advance(0);
                player.Advance(0.16);
                double marker = grip == ContactGrip.Block ? ContactAnimationPlan.BlockEngageImpactSeconds
                    : ContactAnimationPlan.TackleSeekSeconds(grip == ContactGrip.Dive);
                player.Seek(marker, update: true);
                Transform3D rootBefore = attacker.Root.Transform;
                bool blocking = grip == ContactGrip.Block;
                Vector3 toward = (attacker.Root.Position - target.Root.Position).Normalized();
                (Vector3 Right, Vector3 Left) goals = blocking
                    ? (target.Hands!.BlockSpot(HandSpot.Chest, -1f, toward), target.Hands.BlockSpot(HandSpot.Chest, 1f, toward))
                    : hands.ContactTargets(target, grip) is { } wrap ? (wrap.Right, wrap.Left) : throw new InvalidOperationException("The pair is in reach.");
                float raw = Gap();
                if (blocking)
                {
                    hands.SetBlockHands(target, HandSpot.Chest, 1f, HandSpot.Chest, 1f);
                }
                else
                {
                    hands.SetContact(target, grip, fitTacklePose: true);
                }

                // Blocking hands travel to their spots; each frame starts from the clip again.
                for (int frame = 0; frame < (blocking ? 20 : 1); frame++)
                {
                    player.Seek(marker, update: true);
                    hands._ProcessModificationWithDelta(blocking ? 1.0 / 60 : 0.1);
                }

                float aligned = Gap();
                Require(attacker.Root.Transform == rootBefore, "Pair fitting affects the rig pose only.");
                Require(aligned < raw && aligned < 0.10f, $"Pair alignment should bring the hands closer for {grip} at {angle}. Raw={raw}, aligned={aligned}.");
                rawTotal += raw;
                alignedTotal += aligned;
                GD.Print(FormattableString.Invariant($"OPENGRIDIRON_CONTACT_GAP grip={grip} angle_rad={angle:F2} raw_m={raw:F3} aligned_m={aligned:F3}"));

                float Gap() => (hands.Palm(right: true).DistanceTo(goals.Right) + hands.Palm(right: false).DistanceTo(goals.Left)) / 2;
            }
        }

        hands.SetContact(null, ContactGrip.None);
        for (int frame = 0; frame < 20; frame++)
        {
            hands._ProcessModificationWithDelta(1.0 / 60);
        }

        Require(!hands.Active, "Pair alignment should fade away when there is no committed contact.");
        attacker.Root.Transform = attackerStart;
        target.Root.Transform = targetStart;
        attacker.Reset();
        target.Reset();
        GD.Print(FormattableString.Invariant($"OPENGRIDIRON_PAIRED_HANDS_OK pairs=9 raw_m={rawTotal / 9:F3} aligned_m={alignedTotal / 9:F3}"));
    }

    private static void CheckInputs()
    {
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.E, Pressed = true }) ==
            ContactCommand.Tackle, "Keyboard tackle binding.");
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Q, Pressed = true }) ==
            ContactCommand.Block, "Keyboard block binding.");
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.F, Pressed = true }) ==
            ContactCommand.Shed, "Keyboard shed binding.");
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.X, Pressed = true }) ==
            ContactCommand.ProtectBall, "Keyboard protect-ball binding.");
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.G, Pressed = true }) ==
            ContactCommand.Recover, "Keyboard recover binding.");
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true }) ==
            ContactCommand.PassBall, "Keyboard pass binding.");
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Tab, Pressed = true }) ==
            ContactCommand.SwitchController, "Keyboard controller-switch binding.");
        Require(ContactControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Z, Pressed = true }) ==
            ContactCommand.CycleTarget, "Keyboard target binding.");
        Require(ContactControls.CommandFor(new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true }) ==
            ContactCommand.Primary, "Gamepad primary action binding.");
        Require(ContactControls.CommandFor(new InputEventJoypadButton { ButtonIndex = JoyButton.Y, Pressed = true }) ==
            ContactCommand.Tackle, "Gamepad tackle binding.");
        Require(ContactControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.DpadUp,
            Pressed = true
        }) == ContactCommand.SwitchController, "Gamepad controller-switch binding.");
        Require(ContactControls.NextCamera(ContactCameraMode.Follow) == ContactCameraMode.Overhead &&
            ContactControls.NextCamera(ContactCameraMode.Overhead) == ContactCameraMode.Ball &&
            ContactControls.NextCamera(ContactCameraMode.Ball) == ContactCameraMode.Follow, "Camera cycle.");
        Require(ContactOptionsParser.NextDebug(ContactDebug.Off) == ContactDebug.Contact &&
            ContactOptionsParser.NextDebug(ContactDebug.All) == ContactDebug.Off, "Debug cycle.");
    }

    private static void CheckOptions()
    {
        ContactSetup open = ContactOptionsParser.Parse(["--contact"]);
        Require(open.Options.Drill == ContactDrillKind.OpenFieldTackle, "Default contact drill is open-field tackle.");
        Require(open.Options.Defenders == 1 && open.Options.Blockers == 0, "Default contact rosters.");
        Require(open.Debug == ContactDebug.Off, "Debug defaults off.");

        ContactSetup line = ContactOptionsParser.Parse(["--contact", "--drill", "line-battle"]);
        Require(line.Options.Drill == ContactDrillKind.LineBattle && line.Options.Blockers == 1,
            "Line battle supplies the one required blocker.");

        ContactSetup contested = ContactOptionsParser.Parse(["--contact-check", "--drill", "contested", "--seed", "7",
            "--defenders", "2", "--blockers", "1", "--angle", "15", "--carrier-speed", "0.5", "--debug", "all"]);
        Require(contested.Options.Drill == ContactDrillKind.ContestedPassing &&
            contested.Options.Seed == 7 && contested.Options.Defenders == 2 && contested.Options.Blockers == 1 &&
            Near(contested.Options.ApproachAngleDegrees, 15) && Near(contested.Options.CarrierStartSpeedFactor, 0.5f) &&
            contested.Debug == ContactDebug.All, "Contact option mapping.");

        RequireThrows(() => ContactOptionsParser.Parse(["--contact", "--drill", "line-battle", "--blockers", "0"]),
            "Line battle rejects zero blockers.");
        RequireThrows(() => ContactOptionsParser.Parse(["--contact", "--defenders", "0"]),
            "Defenders are bounded.");
        RequireThrows(() => ContactOptionsParser.Parse(["--contact", "--angle", "91"]),
            "Angle is bounded.");
        RequireThrows(() => ContactOptionsParser.Parse(["--contact", "--carrier-speed", "1.5"]),
            "Carrier start speed is bounded.");
        RequireThrows(() => ContactOptionsParser.Parse(["--contact", "--drill", "carrier-contact",
                "--defenders", "21", "--blockers", "3"]),
            "Carrier contact caps the total participant count.");
        RequireThrows(() => ContactOptionsParser.Parse(["--contact", "--unknown", "1"]),
            "Unknown contact options are rejected.");
    }

    private static void CheckProfiles()
    {
        ContactOptions open = ContactDrill.Resolve(new ContactOptions(ContactDrillKind.OpenFieldTackle));
        Require(Near(open.Carrier!.CollisionRadiusMeters, ContactRoles.RunningBackRadius),
            "Running-back collision radius matches ContactProfiles.");
        Require(Near(open.Defender!.CollisionRadiusMeters, ContactRoles.LinebackerRadius),
            "Linebacker collision radius matches ContactProfiles.");

        ContactOptions line = ContactDrill.Resolve(new ContactOptions(ContactDrillKind.LineBattle, Blockers: 2,
            Defenders: 2));
        Require(Near(line.Carrier!.CollisionRadiusMeters, ContactRoles.QuarterbackRadius),
            "Line-battle quarterback radius matches ContactProfiles.");
        Require(Near(line.Blocker!.CollisionRadiusMeters, ContactRoles.OffensiveLinemanRadius),
            "Offensive-lineman radius matches ContactProfiles.");
        Require(Near(line.Defender!.CollisionRadiusMeters, ContactRoles.DefensiveLinemanRadius),
            "Defensive-lineman radius matches ContactProfiles.");

        ContactOptions contested = ContactDrill.Resolve(new ContactOptions(ContactDrillKind.ContestedPassing));
        Require(Near(contested.Carrier!.CollisionRadiusMeters, ContactRoles.QuarterbackRadius),
            "Contested quarterback radius matches ContactProfiles.");
        Require(Near(contested.Defender!.CollisionRadiusMeters, ContactRoles.LinebackerRadius),
            "Contested defender radius matches ContactProfiles.");

        ContactOptions carrier = ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact));
        Require(Near(carrier.Carrier!.CollisionRadiusMeters, ContactRoles.RunningBackRadius),
            "Carrier-contact radius matches ContactProfiles.");
        Require(Near(carrier.Blocker!.CollisionRadiusMeters, ContactRoles.OffensiveLinemanRadius),
            "Carrier-contact blocker radius matches ContactProfiles.");

        Require(Near(ContactRoles.PinnedRadius("QB"), ContactRoles.QuarterbackRadius) &&
            Near(ContactRoles.PinnedRadius("RB"), ContactRoles.RunningBackRadius) &&
            Near(ContactRoles.PinnedRadius("WR"), ContactRoles.WideReceiverRadius) &&
            Near(ContactRoles.PinnedRadius("LB"), ContactRoles.LinebackerRadius) &&
            Near(ContactRoles.PinnedRadius("OL"), ContactRoles.OffensiveLinemanRadius) &&
            Near(ContactRoles.PinnedRadius("DL"), ContactRoles.DefensiveLinemanRadius),
            "Pinned client collision table stays in sync.");
    }

    // 46 before the tackling overhaul, then its strikes, holds, paired finishes, misses, escapes and rises (128),
    // then line play, receiving, running and the carrier moves (330), then the quarterback, exchanges, kicks and two-man plays.
    // Every one is in the asset (check_m3.py) and has a way to be reached.
    private const int ClipCount = 1171;

    private static void CheckAnimationPlan()
    {
        Require(ContactAnimationPlan.TackleClip(dive: false) == ContactAnimationPlan.TackleWrap &&
            ContactAnimationPlan.TackleClip(dive: true) == ContactAnimationPlan.TackleDive,
            "Tackle style selects the wrap or dive clip.");
        Require(ContactAnimationPlan.ContestClip(SimulationEventKind.CatchCompleted) ==
            ContactAnimationPlan.CatchElevated &&
            ContactAnimationPlan.ContestClip(SimulationEventKind.Interception) == ContactAnimationPlan.CatchElevated &&
            ContactAnimationPlan.ContestClip(SimulationEventKind.PassDefended) == ContactAnimationPlan.PassBreakup,
            "Contest events select the elevated catch or pass-breakup clip.");
        Require(ContactAnimationPlan.AllClips.Length == ClipCount &&
            ContactAnimationPlan.AllClips.Distinct(StringComparer.Ordinal).Count() == ClipCount,
            $"The contact library includes distinct paired tackles, carrier moves, stances and reactions ({ContactAnimationPlan.AllClips.Length}, {ContactAnimationPlan.AllClips.Distinct(StringComparer.Ordinal).Count()} distinct).");
        Require(ContactAnimationPlan.StanceLoops.All(ContactAnimationPlan.AllClips.Contains),
            "Every held stance loop is part of the contact library.");
        Require(ContactAnimationPlan.PreSnapStance("QB") is null &&
            ContactAnimationPlan.PreSnapStance("WR") == ContactAnimationPlan.ReceiverStance &&
            ContactAnimationPlan.PreSnapStance("KR") == ContactAnimationPlan.BackStance &&
            ContactAnimationPlan.PreSnapStance("G") == ContactAnimationPlan.OffensiveLineStance &&
            ContactAnimationPlan.PreSnapStance("DT") == ContactAnimationPlan.DefensiveLineStance &&
            ContactAnimationPlan.PreSnapStance("S") == ContactAnimationPlan.SafetyStance &&
            ContactAnimationPlan.PreSnapStance(null) is null,
            "Roles map to their own pre-snap stance; the quarterback keeps PreSnap.");
        Require(Enumerable.Range(1, 60).All(id =>
            {
                (float delay, float scale) = ContactAnimationPlan.ReactionVariation(id);
                return delay is >= 0 and <= 0.25f && scale is >= 0.93f and <= 1.07f &&
                    ContactAnimationPlan.ReactionVariation(id) == (delay, scale);
            }) &&
            Enumerable.Range(1, 22).Select(id => ContactAnimationPlan.ReactionVariation(id).DelaySeconds)
                .Distinct().Count() > 15,
            "Reaction timing is stable per player and varied across a team.");

        var carrier = Pose(1, 1, 1, 0, 0, 9);
        var ahead = Pose(2, 2, 2, 2, 0, 0);
        var behind = Pose(2, 2, 2, -2, 0, 0);
        var side = Pose(2, 2, 2, 0, 2, 0);
        Require(!ContactAnimationPlan.UseDiveTackle(Snapshot(carrier, ahead), ahead.PlayerId, carrier.PlayerId),
            "A tackler ahead of the carrier selects the wrap.");
        Require(ContactAnimationPlan.UseDiveTackle(Snapshot(carrier, behind), behind.PlayerId, carrier.PlayerId),
            "A trailing tackler selects the dive.");
        Require(ContactAnimationPlan.UseDiveTackle(Snapshot(carrier, side), side.PlayerId, carrier.PlayerId),
            "A side approach selects the dive.");

        PlayerSnapshot leftRollout = QuarterbackMoving(0.6f, 4);
        PlayerSnapshot rightRollout = QuarterbackMoving(0.6f, -4);
        PlayerSnapshot dropping = QuarterbackMoving(-4, 0.2f);
        Require(PassAnimationPlan.MovingClip(Snapshot(leftRollout, ahead), leftRollout.PlayerId) == PassAnimationPlan.RunLeft &&
            PassAnimationPlan.MovingClip(Snapshot(rightRollout, ahead), rightRollout.PlayerId) == PassAnimationPlan.RunRight &&
            PassAnimationPlan.MovingClip(Snapshot(dropping, ahead), dropping.PlayerId) is null,
            "Committed lateral speed selects the matching rollout and a straight dropback keeps its throw profile.");

        static PlayerSnapshot QuarterbackMoving(float forward, float lateral) =>
            new(new EntityId(1), new PlayerId(1), new TeamId(1), NumVector3.Zero,
                new NumVector3(forward, lateral, 0), 0);
    }

    private static MatchSnapshot Snapshot(PlayerSnapshot first, PlayerSnapshot second) =>
        new(new MatchId(31), new SimulationTick(0), new[] { first, second });

    private static PlayerSnapshot Pose(int entity, int player, int team, float x, float y, float velocityX) =>
        new(new EntityId(entity), new PlayerId(player), new TeamId(team), new NumVector3(x, y, 0),
            new NumVector3(velocityX, 0, 0), 0);

    private static void CheckBindings()
    {
        using (var open = ContactDrill.Create(new ContactOptions(ContactDrillKind.OpenFieldTackle)))
        {
            IReadOnlyList<ContactBinding> bindings = ContactRoles.Bindings(
                ContactDrill.Resolve(new ContactOptions(ContactDrillKind.OpenFieldTackle)), open.Snapshot);
            Require(bindings.Count == 2 &&
                bindings[0].Controller == ContactDrill.CarrierController &&
                bindings[0].Player == ContactDrill.CarrierId &&
                bindings[1].Controller == ContactDrill.SecondController &&
                bindings[1].Player == new PlayerId(2), "Open-field controller bindings.");
            CheckBindingAdmission(open, bindings);
        }

        var lineOptions = new ContactOptions(ContactDrillKind.LineBattle, Blockers: 2, Defenders: 2);
        using (var line = ContactDrill.Create(lineOptions))
        {
            IReadOnlyList<ContactBinding> bindings = ContactRoles.Bindings(ContactDrill.Resolve(lineOptions), line.Snapshot);
            Require(bindings.Count == 3 &&
                bindings[1].Controller == ContactDrill.SecondController && bindings[1].Player == new PlayerId(2) &&
                bindings[2].Controller == ContactDrill.ThirdController &&
                bindings[2].Player == new PlayerId(lineOptions.Blockers + 2), "Line-battle controller bindings.");
            CheckBindingAdmission(line, bindings);
        }

        using (var contested = ContactDrill.Create(new ContactOptions(ContactDrillKind.ContestedPassing)))
        {
            IReadOnlyList<ContactBinding> bindings = ContactRoles.Bindings(
                ContactDrill.Resolve(new ContactOptions(ContactDrillKind.ContestedPassing)), contested.Snapshot);
            Require(bindings.Count == 1 && bindings[0].Controller == ContactDrill.CarrierController,
                "Contested passing binds only the quarterback controller.");
            CheckBindingAdmission(contested, bindings);
        }

        using (var carrier = ContactDrill.Create(new ContactOptions(ContactDrillKind.CarrierContact)))
        {
            IReadOnlyList<ContactBinding> bindings = ContactRoles.Bindings(
                ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact)), carrier.Snapshot);
            Require(bindings.Count == 1 && bindings[0].Controller == ContactDrill.CarrierController,
                "Carrier contact binds only the carrier controller.");
            CheckBindingAdmission(carrier, bindings);
        }
    }

    private static void CheckBindingAdmission(MatchRunner runner, IReadOnlyList<ContactBinding> bindings)
    {
        foreach (ContactBinding binding in bindings)
        {
            var command = new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId, binding.Controller, 1,
                new SimulationTick(runner.Snapshot.Tick.Value + 1), binding.Player, new MoveIntent(0.5f, 0, false));
            Require(runner.Submit(binding.Controller, command).IsScheduled,
                $"Controller {binding.Controller.Value} must own {binding.Label}.");
        }
    }

    private static void CheckCommandRejections()
    {
        using var runner = ContactDrill.Create(new ContactOptions(ContactDrillKind.OpenFieldTackle));
        MatchSnapshot before = runner.Snapshot;
        Require(ContactDrill.CarrierController == new ControllerId(1), "The carrier controller is controller 1.");

        Require(Submit(runner, new ControllerId(2), new PlayerId(2), default,
                new ContactIntent(ContactActionKind.Tackle, new PlayerId(1))).Rejection ==
            CommandRejection.Malformed, "A tackle with an explicit target is malformed.");
        Require(Submit(runner, new ControllerId(1), new PlayerId(2), default, default).Rejection ==
            CommandRejection.UnauthorizedController, "Controller 1 cannot submit for player 2.");
        Require(Submit(runner, new ControllerId(1), ContactDrill.CarrierId, default, ContactIntent.Tackle()).Rejection ==
            CommandRejection.DisallowedPhase, "The carrier cannot tackle.");
        Require(Submit(runner, new ControllerId(2), new PlayerId(2), default, ContactIntent.ProtectBall()).Rejection ==
            CommandRejection.DisallowedPhase, "Only the carrier protects the ball.");
        Require(Submit(runner, new ControllerId(2), new PlayerId(2), default,
                ContactIntent.Block(new PlayerId(2))).Rejection == CommandRejection.DisallowedPhase,
            "A player cannot block himself.");
        Require(Submit(runner, new ControllerId(1), ContactDrill.CarrierId, default, ContactIntent.Recover()).Rejection ==
            CommandRejection.DisallowedPhase, "Recover needs a loose ball.");
        Require(Submit(runner, new ControllerId(2), new PlayerId(2), default, ContactIntent.Tackle(2)).Rejection ==
            CommandRejection.Malformed, "Tackle aggressiveness is bounded.");
        Require(ReferenceEquals(before, runner.Snapshot), "Rejected contact commands do not mutate the snapshot.");
    }

    private static CommandReceipt Submit(MatchRunner runner, ControllerId controller, PlayerId player,
        MoveIntent move, ContactIntent contact)
    {
        var command = new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId, controller, 1,
            new SimulationTick(runner.Snapshot.Tick.Value + 1), player, move, default, contact);
        return runner.Submit(controller, command);
    }

    private static Transcript Execute(ContactOptions options)
    {
        using MatchRunner runner = ContactDrill.Create(options);
        MatchSnapshot initial = runner.Snapshot;
        CheckSnapshot(initial);
        var steps = new List<StepResult>();
        bool protects = false;
        long sequence = 0;
        while (steps.Count < MaximumTicks &&
               runner.Snapshot.Contact?.Diagnostics?.RepState != ContactRepState.Ended)
        {
            BallSnapshot? ball = runner.Snapshot.Passing?.Ball;
            bool protect = ball is { Owner: { } owner } && owner == ContactDrill.CarrierId;
            MoveIntent move = options.Drill is ContactDrillKind.OpenFieldTackle or ContactDrillKind.CarrierContact
                ? new MoveIntent(1, 0, true)
                : default;
            sequence++;
            var command = new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId,
                ContactDrill.CarrierController, sequence,
                new SimulationTick(runner.Snapshot.Tick.Value + 1), ContactDrill.CarrierId, move, default,
                protect ? ContactIntent.ProtectBall() : default);
            Require(runner.Submit(ContactDrill.CarrierController, command).IsScheduled,
                $"{options.Drill}: the driven controller command must be admitted.");
            protects |= protect;
            StepResult step = runner.AdvanceOneTick();
            steps.Add(step);
            CheckSnapshot(step.Snapshot);
            if (step.Events.Any(simulationEvent => simulationEvent.Kind == SimulationEventKind.PracticeRepEnded))
            {
                break;
            }
        }

        MatchSnapshot final = runner.Snapshot;
        CheckSnapshot(final);
        bool ended = final.Contact?.Diagnostics?.RepState == ContactRepState.Ended ||
            steps.Any(step => step.Events.Any(simulationEvent =>
                simulationEvent.Kind == SimulationEventKind.PracticeRepEnded));
        int endEvents = steps.Sum(step => step.Events.Count(simulationEvent =>
            simulationEvent.Kind == SimulationEventKind.PracticeRepEnded));
        Require(endEvents <= 1, $"{options.Drill}: PracticeRepEnded must be emitted at most once.");
        Require(!ended || endEvents == 1 || final.Contact?.Diagnostics?.RepState == ContactRepState.Ended,
            $"{options.Drill}: an ended rep needs a committed terminal fact.");
        return new Transcript(initial, steps, runner.ComputeStateHash(), ended, steps.Sum(step => step.Events.Count),
            protects);
    }

    private static void CheckSnapshot(MatchSnapshot snapshot)
    {
        ContactSnapshot contact = snapshot.Contact ??
            throw new InvalidOperationException("Every contact snapshot contains one contact projection.");
        Require(contact.Players.Count == snapshot.Players.Count ||
            snapshot.Tick.Value == 0 && contact.Players.Count == 0,
            "The contact projection is empty only at tick zero or covers the committed roster.");
        if (contact.Players.Count == snapshot.Players.Count)
        {
            for (int index = 0; index < contact.Players.Count; index++)
            {
                PlayerContactSnapshot player = contact.Players[index];
                Require(player.Player == snapshot.Players[index].PlayerId && Enum.IsDefined(player.Status) &&
                    player.Balance is >= 0 and <= 1, "Contact status and balance are valid and roster ordered.");
            }
        }

        ContactDiagnostics diagnostics = contact.Diagnostics ??
            throw new InvalidOperationException("Contact diagnostics are published.");
        Require(Enum.IsDefined(diagnostics.RepState) && Enum.IsDefined(diagnostics.LastTackleOutcome) &&
            Enum.IsDefined(diagnostics.LastTackleReason) && Enum.IsDefined(diagnostics.LastFumbleReason) &&
            Enum.IsDefined(diagnostics.LastContestOutcome) && float.IsFinite(diagnostics.LastClosingSpeedMetersPerSecond) &&
            diagnostics.LastClosingSpeedMetersPerSecond >= 0, "Contact diagnostics are defined and finite.");
        if (contact.Players.Any(player => player.Status == ContactStatus.Downed))
        {
            Require(diagnostics.RepState == ContactRepState.Ended, "A downed player implies an ended contact rep.");
        }

        if (snapshot.Passing is null)
        {
            Require(snapshot.Tick.Value == 0,
                "Only the contact factory's tick-zero state omits the football projection.");
            return;
        }

        PassingSnapshot passing = snapshot.Passing;
        BallSnapshot ball = passing.Ball;
        Require(ball.Id == new FootballId(1) && Enum.IsDefined(ball.Phase) &&
            PassingVisualMath.IsFinite(ball.PositionMeters) && PassingVisualMath.IsFinite(ball.VelocityMetersPerSecond) &&
            PassingVisualMath.IsFinite(ball.AngularVelocityRadiansPerSecond) &&
            PassingVisualMath.IsFinite(ball.Orientation), "The contact ball pose is finite and identified.");
        Require(snapshot.Players.All(player => PassingVisualMath.IsFinite(player.PositionMeters) &&
            PassingVisualMath.IsFinite(player.VelocityMetersPerSecond) && double.IsFinite(player.HeadingRadians)),
            "Contact player poses are finite.");
    }

    private static void CheckTranscript(Transcript first, Transcript second)
    {
        Require(first.Initial.Tick == second.Initial.Tick &&
            first.Initial.Players.SequenceEqual(second.Initial.Players) &&
            ContactEquals(first.Initial.Contact, second.Initial.Contact) &&
            Equals(first.Initial.Passing, second.Initial.Passing),
            "The same contact options initialize the same state.");
        Require(first.Steps.Count == second.Steps.Count,
            "The same contact inputs produce the same number of committed ticks.");
        for (int index = 0; index < first.Steps.Count; index++)
        {
            StepResult left = first.Steps[index];
            StepResult right = second.Steps[index];
            Require(left.Snapshot.Tick == right.Snapshot.Tick &&
                left.Snapshot.Players.SequenceEqual(right.Snapshot.Players) &&
                ContactEquals(left.Snapshot.Contact, right.Snapshot.Contact) &&
                Equals(left.Snapshot.Passing, right.Snapshot.Passing) &&
                left.Events.SequenceEqual(right.Events) &&
                left.AppliedCommands.SequenceEqual(right.AppliedCommands),
                $"The same contact inputs diverged at transcript tick {index}.");
        }

        Require(first.Hash == second.Hash, "The same contact inputs reach the same canonical checkpoint hash.");
        Require(first.Ended == second.Ended && first.EventCount == second.EventCount,
            "The same contact inputs produce the same terminal facts.");
    }

    private static bool ContactEquals(ContactSnapshot? left, ContactSnapshot? right) =>
        left is null && right is null ||
        left is not null && right is not null &&
        left.Players.SequenceEqual(right.Players) &&
        left.Engagements.SequenceEqual(right.Engagements) &&
        Equals(left.Diagnostics, right.Diagnostics);

    private static void PresentTranscript(ContactOptions resolved, ContactView view,
        IReadOnlyList<ContactBinding> bindings, Transcript transcript)
    {
        view.SetDebug(ContactDebug.All);
        view.Reset(transcript.Initial, resolved, bindings);
        MatchSnapshot previous = transcript.Initial;
        PlayerId? driver = bindings.Count > 0 ? bindings[0].Player : null;
        var motions = new Dictionary<PlayerId, PracticeMotion>();
        foreach (StepResult step in transcript.Steps)
        {
            motions.Clear();
            for (int index = 0; index < step.Snapshot.Players.Count; index++)
            {
                PlayerSnapshot current = step.Snapshot.Players[index];
                PlayerSnapshot prior = index < previous.Players.Count ? previous.Players[index] : current;
                motions[current.PlayerId] = PracticeMotion.From(prior, current, 1.0 / 60.0,
                    ContactRoles.PhysicalFor(resolved, current.PlayerId));
            }

            view.Commit(step, previous, motions, transcript.ProtectsCarrier ? driver : null);
            CheckEventClips(view, step);
            view.Present(previous, step.Snapshot, 1, motions, paused: false, driver, null,
                transcript.ProtectsCarrier ? driver : null, CommandRejection.None, "check", default);
            Require(view.Ball.Visible == (step.Snapshot.Passing is not null),
                "The football visibility follows the contact snapshot.");
            Require(view.Ball.Root.Position.IsFinite() &&
                view.Ball.Root.Quaternion.LengthSquared() is > 0.99f and < 1.01f,
                "Every presented football pose is finite and normalized.");
            Require(view.Actors.Values.All(actor => actor.Root.Position.IsFinite()),
                "Every presented contact actor has a finite position.");
            foreach (SimulationEvent simulationEvent in step.Events)
            {
                if (simulationEvent.Kind == SimulationEventKind.CarrierDowned &&
                    view.Actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? downed))
                {
                    Require(downed.InPhysicsTackle || downed.PlayingClip is ContactAnimationPlan.FallForward or
                        ContactAnimationPlan.Grounded or ContactAnimationPlan.WrapDrivenDown or
                        ContactAnimationPlan.WrapDrivenDownRight,
                        "A committed CarrierDowned enters the active physics tackle or grounded fall.");
                }
            }

            previous = step.Snapshot;
        }

        Require(transcript.Steps.Count > 0 && view.Ball.Visible,
            "The contact transcript leaves a visible football representation.");
        Require(view.InteractionLog.Count > 0, "The contact transcript produces an ordered interaction log.");
        Require(view.OverlayVisible, "The contact debug page draws committed circles or leverage.");
    }

    private static void CheckEventClips(ContactView view, StepResult step)
    {
        // A defender can shed a block and tackle on separate manifolds in one committed tick. The last
        // committed event for that actor therefore owns the visible clip; compare once per actor.
        var expected = new Dictionary<PlayerId, string>();
        foreach (SimulationEvent simulationEvent in step.Events)
        {
            switch (simulationEvent.Kind)
            {
                case SimulationEventKind.TackleAttempted:
                    if (view.Actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? tackler))
                    {
                        expected[simulationEvent.PlayerId] = ContactAnimationPlan.TackleClip(
                            ContactAnimationPlan.UseDiveTackle(step.Snapshot, simulationEvent.PlayerId,
                                step.Snapshot.Passing?.Ball.Owner));
                    }

                    break;
                case SimulationEventKind.TackleBroken:
                    expected[simulationEvent.PlayerId] = ContactAnimationPlan.BrokenTackle;
                    if (step.Snapshot.Contact?.Diagnostics is
                        { LastTackleOutcome: TackleOutcome.BrokenByCarrier, LastTackler: { } beaten })
                    {
                        expected[beaten] = ContactAnimationPlan.Stumble;
                    }

                    break;
                case SimulationEventKind.CarrierDowned:
                case SimulationEventKind.QuarterbackSacked:
                    Require(view.Actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? downedActor) &&
                        downedActor.InPhysicsTackle,
                        $"Downed carrier P{simulationEvent.PlayerId.Value} must enter active physics tackle.");
                    expected.Remove(simulationEvent.PlayerId);
                    if (step.Snapshot.Contact?.Diagnostics is
                        {
                            LastTackleOutcome: TackleOutcome.Completed or TackleOutcome.Assisted,
                            LastTackler: { } finisher
                        } && finisher != simulationEvent.PlayerId)
                    {
                        Require(view.Actors.TryGetValue(finisher, out ContactActor? finishActor) &&
                            finishActor.InPhysicsTackle,
                            $"Finishing tackler P{finisher.Value} must enter active physics tackle.");
                        expected.Remove(finisher);
                    }

                    break;
                case SimulationEventKind.ContactEngaged:
                    {
                        EngagementSnapshot? engagement = step.Snapshot.Contact?.Engagements
                            .FirstOrDefault(candidate => candidate.Blocker == simulationEvent.PlayerId);
                        expected[simulationEvent.PlayerId] = ContactAnimationPlan.BlockEngage;
                        if (engagement is { Blocker.Value: > 0 } blocked)
                        {
                            expected[blocked.Defender] = ContactAnimationPlan.BullRush;
                        }

                        break;
                    }
                case SimulationEventKind.BlockShed:
                    expected[simulationEvent.PlayerId] = ContactAnimationPlan.BlockShed;
                    break;
                case SimulationEventKind.CatchCompleted:
                case SimulationEventKind.Interception:
                    expected[simulationEvent.PlayerId] = ContactAnimationPlan.CatchElevated;
                    break;
                case SimulationEventKind.PassDefended:
                    expected[simulationEvent.PlayerId] = ContactAnimationPlan.PassBreakup;
                    break;
                default:
                    break;
            }
        }

        foreach ((PlayerId player, string clip) in expected)
        {
            Require(view.Actors.TryGetValue(player, out ContactActor? actor) && actor.LastStartedClip == clip,
                $"The last committed contact event for P{player.Value} selects {clip}.");
        }
    }

    private static void CheckView(ContactPractice practice, ContactView view, Transcript transcript)
    {
        Require(view.Actors.Count == transcript.Initial.Players.Count,
            "Every authoritative contact player has one visual actor.");
        Require(view.ContactRigCount == view.Actors.Count, "Every contact actor uses the M3 rig.");
        Require(view.UnboundClipCount == 0, "All contact and borrowed locomotion tracks bind on PracticeHumanoid.");
        Require(view.Actors.Values.All(actor => ContactAnimationPlan.AllClips.All(clip => actor.Clips.Contains(clip))),
            "Every actor exposes the priority contact clips, including the paired tackle poses.");
        Require(view.Actors.Values.All(actor => Near(actor.CollisionRadius,
            ContactRoles.CollisionRadius(practice.Resolved, actor.PlayerId))),
            "Actor collision rings use the resolved contact profile radius.");
        Require(view.Ball.Root is not null, "The football visual exists.");
        Require(view.Actors.Values.All(actor => actor.DebugVisible),
            "The contact debug page enables every status label and balance bar.");
        Require(view.StatusText.Contains("Contact drill", StringComparison.Ordinal),
            "The HUD identifies the contact drill.");
        Require(view.DebugText.Contains("committed contact", StringComparison.OrdinalIgnoreCase),
            "The contact debug page lists committed contact state.");

        ContactCameraMode camera = view.CameraMode;
        view.CycleCamera();
        Require(view.CameraMode != camera, "Camera control changes the presentation camera.");
        view.CycleCamera();
        view.CycleCamera();
        Require(view.CameraMode == camera, "Camera control cycles through all three modes.");

        ContactDebug debug = view.DebugMode;
        view.CycleDebug();
        Require(view.DebugMode != debug, "Debug control changes the contact page.");
        view.SetDebug(debug);

        ContactActor? rigged = view.Actors.Values.FirstOrDefault(actor => actor.HasRig);
        if (rigged is not null)
        {
            bool showing = rigged.ShowingRig;
            view.ToggleModel();
            Require(rigged.ShowingRig != showing, "Model toggle switches a contact rig to its capsule fallback.");
            view.ToggleModel();
            Require(rigged.ShowingRig == showing, "Model toggle restores the contact rig.");
        }
    }

    private static void CheckControls(ContactPractice practice, ContactView view)
    {
        practice.ApplyForCheck(ContactCommand.Reset);
        Require(practice.Current.Tick.Value == 0, "Contact reset rebuilds tick zero.");

        if (practice.Bindings.Count > 1)
        {
            PlayerId before = practice.CurrentBinding!.Player;
            practice.ApplyForCheck(ContactCommand.SwitchController);
            Require(practice.CurrentBinding!.Player != before, "Controller switch changes the driven participant.");
            practice.ApplyForCheck(ContactCommand.SwitchController);
        }

        if (ContactRoles.Opponents(practice.Current, practice.CurrentBinding!.Player).Count > 0)
        {
            practice.ApplyForCheck(ContactCommand.CycleTarget);
            Require(practice.ExplicitTarget is not null, "Target cycling selects a cross-team opponent.");
        }

        ContactCameraMode camera = view.CameraMode;
        practice.ApplyForCheck(ContactCommand.Camera);
        Require(view.CameraMode != camera, "Contact camera control reaches the view.");
        view.CycleCamera();
        view.CycleCamera();

        ContactDebug debug = view.DebugMode;
        practice.ApplyForCheck(ContactCommand.Debug);
        Require(view.DebugMode != debug, "Contact debug control reaches the view.");
        view.CycleDebug();
        view.CycleDebug();
        view.CycleDebug();

        bool paused = practice.Paused;
        practice.ApplyForCheck(ContactCommand.Pause);
        Require(practice.Paused != paused, "Contact pause control toggles the driver.");
        if (practice.Paused)
        {
            long tick = practice.Current.Tick.Value;
            practice.ApplyForCheck(ContactCommand.Step);
            Require(practice.Current.Tick.Value == tick + 1, "Contact step advances exactly one committed tick.");
            practice.ApplyForCheck(ContactCommand.Pause);
        }

        practice.ApplyForCheck(ContactCommand.Reset);
        Require(practice.Current.Tick.Value == 0, "The final contact reset rebuilds tick zero.");
    }

    private static ContactOptions ForCheck(ContactOptions options, ContactDrillKind drill, bool preserveCounts)
    {
        if (preserveCounts)
        {
            return options with
            {
                Drill = drill,
                Blockers = drill == ContactDrillKind.LineBattle
                ? Math.Max(1, options.Blockers)
                : options.Blockers
            };
        }

        // The non-selected scenarios are a fixed regression sweep. Bound their rosters below the
        // authority's initial-pose limits so an extreme user count for one drill cannot fail another.
        int blockers = Math.Clamp(options.Blockers, 0, 3);
        return drill switch
        {
            ContactDrillKind.LineBattle => options with
            {
                Drill = drill,
                Blockers = Math.Max(1, blockers),
                Defenders = 4
            },
            ContactDrillKind.ContestedPassing => options with { Drill = drill, Blockers = blockers, Defenders = 3 },
            ContactDrillKind.CarrierContact => options with { Drill = drill, Blockers = blockers, Defenders = 4 },
            _ => options with
            {
                Drill = drill,
                Blockers = blockers,
                Defenders = Math.Clamp(options.Defenders, 1, 21)
            }
        };
    }

    private static bool Near(float actual, float expected) => MathF.Abs(actual - expected) < 0.0001f;

    private static void RequireThrows(Action action, string message)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record Transcript(
        MatchSnapshot Initial, IReadOnlyList<StepResult> Steps, string Hash, bool Ended, int EventCount,
        bool ProtectsCarrier);
}

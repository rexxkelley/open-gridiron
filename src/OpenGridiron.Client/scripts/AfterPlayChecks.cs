// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;
using FieldVector = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// After-the-whistle presentation checks, run by <c>--exhibition-check</c>. The planner scenarios are plain C# over
/// synthetic snapshots; the hand-off check drives a seeded AI exhibition through presented whistles.
/// </summary>
internal static class AfterPlayChecks
{
    private const float Frame = 1f / 60f;
    // A sprinting player sheds at most this much speed in one 60 Hz frame (no running-to-standing snap).
    private const float MaxSpeedDropPerFrame = 0.6f;

    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        float incompleteDrop = CheckIncompletion();
        CheckGroundedPassBounce();
        float tackleDrop = CheckTackle();
        float pileDrop = CheckRunPlayPile();
        float turnoverDrop = CheckTurnoverChoreography();
        float scoreDrop = CheckTouchdown();
        CheckHuddleCarry();
        float maxPlannerDrop = MathF.Max(MathF.Max(incompleteDrop, tackleDrop),
            MathF.Max(MathF.Max(pileDrop, turnoverDrop), scoreDrop));
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_AFTER_PLAY_PLANNER_OK max_drop_per_frame={maxPlannerDrop:F3}"));
        AfterPlayReactionChecks.Run(host);
        CheckTurnoverAndReactions(host);
        LimbAnatomyChecks.Run(host);
        CheckPositionBodyTypes(host);
        CheckExhibitionHandOff(host);
        CheckExhibitionHandOff(host, snapOnly: true);
        CheckLiveKickReturnContinuity(host);
    }

    /// <summary>
    /// A seeded AI punt from a forced fourth down, presented at a fixed 60 Hz step from the snap of the punt to the
    /// snap of the next scrimmage play: the whistle hands into the same after-play as scrimmage (tackled players rise
    /// through the get-up cue, never popped upright), no actor root or drawn ball jumps between frames, and the
    /// camera glides from the kick shot to the huddle instead of cutting.
    /// </summary>
    private static void CheckLiveKickReturnContinuity(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        RulesetDefinition rules = RulesetCatalog.Pro2025;
        var down = new DownDistanceState(4, 10, 30, 40, false, 0, false, false);
        string? last = null;
        foreach (ulong seed in new ulong[] { 42, 43, 44, 45, 46, 47 })
        {
            var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Ai, ControlMode.Ai,
                rules, seed, QuarterLengthSeconds: 300, OvertimeEnabled: false);
            var controller = new ExhibitionController(config, GameplayFeelConfig.Default,
                new MainMenuRouter.ReviewForcedSeries(rules, down));
            host.AddChild(controller);
            controller.SetProcess(false);
            try
            {
                last = PresentPuntReturn(controller, seed);
                if (last.StartsWith("OK", StringComparison.Ordinal))
                {
                    GD.Print("OPENGRIDIRON_LIVE_KICK_CONTINUITY_OK " + last[3..]);
                    return;
                }
            }
            finally
            {
                host.RemoveChild(controller);
                controller.QueueFree();
            }
        }

        throw new InvalidOperationException($"No seeded punt ended in a tackled return ({last}).");
    }

    private static string PresentPuntReturn(ExhibitionController controller, ulong seed)
    {
        for (int tick = 0; tick < 20_000; tick++)
        {
            ExhibitionSnapshot s = controller.Match.Snapshot;
            if (s.DownDistance.Down == 4 && !s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection)
            {
                break;
            }

            Require(s.Phase != ExhibitionPhase.Final, "The forced fourth down never came up.");
            controller.AdvanceOneAuthoritativeTick();
        }

        controller.EnablePresentationForCheck();
        const float MaxRootStep = 0.35f;
        const float MaxBallStep = 0.5f;
        bool whistled = false;
        bool finished = false;
        int frames = 0;
        float worstRoot = 0;
        string worstRootAt = "";
        float worstBall = 0;
        string worstBallAt = "";
        float worstCamera = 0;
        int rose = 0;
        var tackled = new HashSet<PlayerId>();
        Dictionary<PlayerId, ContactActor>? actors = null;
        var roots = new Dictionary<PlayerId, Vector3>();
        var clips = new Dictionary<PlayerId, string?>();
        int anchored = 0;
        Vector3? ball = null;
        bool ballHeld = false;
        bool appeared = false;
        int appearedAt = -10;
        int freeBallFrames = 0;
        Vector3? camera = null;
        for (int frame = 0; frame < 12_000; frame++)
        {
            controller._Process(Frame);
            ExhibitionSnapshot s = controller.Match.Snapshot;
            if (!whistled)
            {
                if (s.KickLive is { Kind: not KickKind.Punt })
                {
                    return $"seed {seed}: the fourth down was not a punt ({s.KickLive.Kind})";
                }

                if (s.KickLive?.Outcome is null)
                {
                    if (s.Phase == ExhibitionPhase.LivePlay && s.KickLive is null && s.ActivePlaySnapshot is not null)
                    {
                        return $"seed {seed}: the fourth down was run as a scrimmage play";
                    }

                    continue;
                }

                whistled = true;
                if (s.KickLive.Outcome.ResultKind != KickResultKind.Returned ||
                    s.KickLive.Players.Contact?.Diagnostics?.LastTackleOutcome != TackleOutcome.Completed)
                {
                    return $"seed {seed}: the punt ended {s.KickLive.Outcome.ResultKind} without a tackle";
                }
            }

            frames++;
            // Anyone on the turf once the kick view hands over must rise through the get-up, not pop.
            if (!finished && !controller.IsPresentingKickForCheck)
            {
                finished = true;
                AfterPlayChoreography plan = controller.AfterPlayForCheck ??
                    throw new InvalidOperationException("A tackled punt return must start the after-play.");
                Require(controller.IsAfterPlayFromKickForCheck, "The kick's after-play must run on the live-kick actors.");
                foreach ((PlayerId id, ContactActor actor) in controller.ActivePlayActorsForCheck)
                {
                    if (actor.OnGround)
                    {
                        tackled.Add(id);
                        Require(plan.GetUpAt(id) >= 0, $"Downed P{id.Value} must have a get-up cue.");
                    }
                }

                Require(tackled.Count > 0, "The tackle must leave somebody on the turf at the hand-over.");
            }

            if (finished)
            {
                foreach (PlayerId id in tackled.ToArray())
                {
                    if (controller.ActivePlayActorsForCheck.TryGetValue(id, out ContactActor? actor) && !actor.OnGround)
                    {
                        Require(ContactAnimationPlan.IsGetUp(actor.LastStartedClip) || !actor.HasRig,
                            $"Tackled P{id.Value} must rise through the get-up clip, found {actor.LastStartedClip ?? "none"}.");
                        rose++;
                        tackled.Remove(id);
                    }
                }
            }

            Camera3D? shot = controller.GetViewport().GetCamera3D();
            Vector3? cameraNow = shot?.GlobalPosition;
            if (camera is { } before && cameraNow is { } now)
            {
                worstCamera = MathF.Max(worstCamera, before.DistanceTo(now));
            }

            camera = cameraNow;
            IReadOnlyDictionary<PlayerId, ContactActor> current = controller.ActivePlayActorsForCheck;
            bool rebuilt = actors is not null && !ReferenceEquals(actors, current);
            foreach ((PlayerId id, ContactActor actor) in current)
            {
                Vector3 at = actor.Root.GlobalPosition with { Y = 0 };
                if (!rebuilt && ContactAnimationPlan.IsGetUp(actor.LastStartedClip) &&
                    !ContactAnimationPlan.IsGetUp(clips.GetValueOrDefault(id)))
                {
                    // The get-up re-roots the actor under the body the tackle left on the turf; the body stays put.
                    anchored++;
                    continue;
                }

                float step = !rebuilt && roots.TryGetValue(id, out Vector3 was) ? was.DistanceTo(at)
                    : roots.Count == 0 ? 0 : roots.Values.Min(was2 => was2.DistanceTo(at));
                if (step > worstRoot)
                {
                    worstRoot = step;
                    worstRootAt = $"P{id.Value} frame {frames} {s.Phase}{(rebuilt ? " rebuild" : "")} " +
                        $"clip={actor.LastStartedClip} ground={actor.OnGround} getUpAt={controller.AfterPlayForCheck?.GetUpAt(id)} " +
                        $"t={controller.AfterPlayForCheck?.ElapsedSeconds}";
                }
            }

            actors = current as Dictionary<PlayerId, ContactActor>;
            clips = current.ToDictionary(static pair => pair.Key, static pair => pair.Value.LastStartedClip);
            roots = current.ToDictionary(static pair => pair.Key, static pair => pair.Value.Root.GlobalPosition with { Y = 0 });
            bool kickBall = controller.IsPresentingKickForCheck &&
                controller.KickPresentationForCheck is { BallVisibleForCheck: true };
            Vector3? drawn = kickBall ? controller.KickPresentationForCheck!.BallWorldForCheck
                : controller.PlayBallVisibleForCheck ? controller.BallVisualPositionForCheck : null;
            bool heldNow = kickBall ? controller.KickPresentationForCheck!.BallHeldForCheck : controller.PlayBallHeldForCheck;
            bool appears = controller.BallRelayForCheck is { Appeared: true };
            appearedAt = appears && !appeared ? frames : appearedAt;
            appeared = appears;
            if (drawn is { } drawnBall)
            {
                // A ball in the hands follows the skeleton, which headless runs never update; the free ball (on the
                // turf, tossed to the spot, set at the line) is drawn from these positions and must never jump. The one
                // cut allowed is an umpire who is still on his way appearing at the spot with it, drawn that frame or the next.
                bool measured = !(heldNow && ballHeld) && frames - appearedAt > 1;
                freeBallFrames += heldNow ? 0 : 1;
                float step = measured && ball is { } wasBall ? wasBall.DistanceTo(drawnBall) : 0;
                if (step > worstBall)
                {
                    worstBall = step;
                    worstBallAt = $"frame {frames} {s.Phase}";
                }

                ball = drawnBall;
                ballHeld = heldNow;
            }

            if (s.Phase == ExhibitionPhase.LivePlay && s.KickLive is null && s.ActivePlaySnapshot is not null)
            {
                break;
            }
        }

        Require(finished && controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay,
            $"seed {seed}: the next scrimmage snap must follow the punt return (phase {controller.Match.Snapshot.Phase}).");
        Require(rose > 0 && tackled.Count == 0,
            $"seed {seed}: every tackled player must rise through the get-up clip (rose {rose}, still down {tackled.Count}).");
        Require(worstRoot <= MaxRootStep,
            $"seed {seed}: an actor jumps {worstRoot:F2} m in one frame between the whistle and the snap ({worstRootAt}).");
        Require(ball is not null && worstBall <= MaxBallStep,
            $"seed {seed}: the drawn ball jumps {worstBall:F2} m in one frame between the whistle and the snap ({worstBallAt}).");
        Require(worstCamera <= 2.5f,
            $"seed {seed}: the camera cuts {worstCamera:F1} m between the whistle and the snap.");
        return string.Create(CultureInfo.InvariantCulture,
            $"OK seed={seed} frames={frames} rose={rose} get_up_anchors={anchored} max_root_step={worstRoot:F3} max_ball_step={worstBall:F3} free_ball_frames={freeBallFrames} " +
            $"max_camera_step={worstCamera:F2}");
    }

    private static void CheckGroundedPassBounce()
    {
        MatchSnapshot players = Whistle(static (_, p) => p);
        float turf = FootballProperties.Reference.RadiusMeters;
        BallSnapshot live = new(new FootballId(1), BallPhase.InFlight, null,
            new FieldPoint(10f, 0, turf + 0.08f), new FieldPoint(16f, 1f, -9f),
            System.Numerics.Quaternion.Identity, new FieldPoint(32f, 0, 0));
        BallSnapshot dead = live with
        {
            Phase = BallPhase.Dead,
            PositionMeters = new FieldPoint(10.1f, 0, turf),
            VelocityMetersPerSecond = FieldPoint.Zero,
            AngularVelocityRadiansPerSecond = FieldPoint.Zero
        };
        var whistle = new MatchSnapshot(players.MatchId, players.Tick, players.Players,
            new PassingSnapshot(dead, players.Tick, default(PassDiagnostics) with { Outcome = PassOutcome.Incomplete }));
        var priorTick = new SimulationTick(whistle.Tick.Value - 1);
        var previous = new MatchSnapshot(whistle.MatchId, priorTick, players.Players,
            new PassingSnapshot(live, priorTick, default));
        var plan = new AfterPlayChoreography(Setup(whistle, AfterPlayOutcome.Incomplete, grounded: [],
            carrier: null, receiver: null, defender: null) with
        { Previous = previous });

        BallSnapshot impact = plan.SampleAt(0f).Passing!.Ball;
        BallSnapshot rebound = plan.SampleAt(0.2f).Passing!.Ball;
        BallSnapshot rest = plan.SampleAt(plan.SettledSeconds + Frame).Passing!.Ball;
        Require(impact.PositionMeters == dead.PositionMeters && impact.VelocityMetersPerSecond.Z > 0 &&
            rebound.PositionMeters.X > impact.PositionMeters.X && rebound.PositionMeters.Z > turf + 0.3f &&
            rebound.Orientation != impact.Orientation && rest.Phase == BallPhase.Dead &&
            rest.VelocityMetersPerSecond == FieldPoint.Zero && MathF.Abs(rest.PositionMeters.Z - turf) < 0.001f &&
            whistle.Passing!.Ball == dead,
            "A grounded incompletion must rebound and settle from the committed impact point.");
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_GROUNDED_PASS_BOUNCE_OK rebound_m={rebound.PositionMeters.Z - turf:F2}"));
    }

    private static float CheckIncompletion()
    {
        MatchSnapshot whistle = Whistle(static (id, p) => id switch
        {
            2 => With(p, position: new FieldPoint(18, 8, 0), velocity: new FieldPoint(8.2f, 0.6f, 0)),
            13 => With(p, position: new FieldPoint(17, 9, 0), velocity: new FieldPoint(7.6f, 0.2f, 0)),
            3 => With(p, velocity: new FieldPoint(6.5f, -3f, 0)),
            _ => p
        });
        AfterPlaySetup setup = Setup(whistle, AfterPlayOutcome.Incomplete, grounded: [], carrier: null,
            receiver: new PlayerId(2), defender: new PlayerId(13));
        var plan = new AfterPlayChoreography(setup);
        float drop = SweepContinuity(plan, whistle, "incompletion");
        RequireDeterministic(setup);

        // The receiver and his defender finish their stride and pull up over a second or two, not at the whistle.
        PlayerSnapshot receiverLate = Pose(plan.SampleAt(0.4f), 2);
        Require(Speed(receiverLate) > 0.5f * 8.2f && receiverLate.PositionMeters.X > 18 + 2.5f,
            "An incomplete pass must leave the receiver still running his route for a few steps.");
        Require(Speed(Pose(plan.SampleAt(AfterPlayChoreography.MaxCoastSeconds + 0.01f), 2)) < 0.05f,
            "The receiver must have pulled up by the end of the coast.");
        Require(plan.ReactionFor(new PlayerId(13)) == AfterPlayReaction.CelebrateTeam &&
            plan.ReactionFor(new PlayerId(2)) == AfterPlayReaction.Dejected,
            "The breakup defender celebrates and the intended receiver hangs his head.");
        Require(plan.Cues.Any(static cue => cue.Kind == AfterPlayCueKind.React && cue.Player.Value == 13 && cue.AtSeconds > 0.8f),
            "The breakup celebration must wait until the defender has slowed down.");
        return drop;
    }

    private static float CheckTackle()
    {
        MatchSnapshot whistle = Whistle(static (id, p) => id switch
        {
            5 => With(p, position: new FieldPoint(6, -2, 0), velocity: new FieldPoint(5f, 0, 0)),
            14 => With(p, position: new FieldPoint(6.6f, -2.4f, 0), velocity: new FieldPoint(-3f, 0, 0)),
            15 => With(p, position: new FieldPoint(6.2f, -1.2f, 0)),
            // A pursuer arriving at full speed from 6 m out must pull up short of the pile.
            16 => With(p, position: new FieldPoint(12, -2, 0), velocity: new FieldPoint(-7.5f, 0, 0)),
            _ => p
        });
        PlayerId[] grounded = [new(5), new(14), new(15)];
        AfterPlaySetup setup = Setup(whistle, AfterPlayOutcome.Tackle, grounded, carrier: new PlayerId(5),
            receiver: null, defender: null) with
        { FirstDown = true, YardsGained = 12 };
        var plan = new AfterPlayChoreography(setup);
        float drop = SweepContinuity(plan, whistle, "tackle");
        RequireDeterministic(setup);

        Require(plan.SettledSeconds <= AfterPlayChoreography.MaxSettleSeconds, "The after-play must settle within its cap.");
        foreach (PlayerId id in grounded)
        {
            float rise = plan.GetUpAt(id);
            Require(rise is >= 0.85f and <= 1.5f, $"P{id.Value} must stay down for a short beat, then rise (rise={rise}).");
            Require(rise + AfterPlayChoreography.GetUpSeconds <= plan.SettledSeconds + 0.001f,
                $"P{id.Value} must be on his feet inside the after-play window.");
            FieldPoint down = Pose(whistle, id.Value).PositionMeters;
            Require(FieldPoint.Distance(Pose(plan.SampleAt(rise - 0.01f), id.Value).PositionMeters, down) < 0.001f,
                $"P{id.Value} must stay where he went down until he gets up.");
            Require(plan.Cues.Count(cue => cue.Player == id && cue.Kind == AfterPlayCueKind.GetUp) == 1,
                $"P{id.Value} must get exactly one get-up cue.");
        }

        float closest = float.MaxValue;
        for (float t = 0; t < 2.5f; t += Frame)
        {
            closest = MathF.Min(closest, FieldPoint.Distance(Pose(plan.SampleAt(t), 16).PositionMeters, new FieldPoint(6, -2, 0)));
        }

        Require(closest > 0.95f, $"The pursuer must pull up short of the downed carrier (closest {closest:F2} m).");

        // A first down sends the nearest teammate over to the carrier.
        float before = NearestTeammate(plan.SampleAt(0), 5);
        float after = NearestTeammate(plan.SampleAt(plan.SettledSeconds), 5);
        Require(after < before - 3f, $"A teammate must jog over to the ball carrier ({before:F1} -> {after:F1} m).");

        // A slow frame can cross the cue by up to 100 ms. The get-up still anchors exactly once.
        var anchored = new AfterPlayChoreography(setup);
        PlayerId risingPlayer = new(5);
        anchored.Advance(anchored.GetUpAt(risingPlayer) - 0.001f);
        Require(anchored.Advance(0.1).Any(cue => cue.Player == risingPlayer && cue.Kind == AfterPlayCueKind.GetUp),
            "A slow frame must still dispatch the get-up cue.");
        anchored.AnchorRestingBody(risingPlayer, new FieldVector(0.8f, 0.3f), Math.PI / 2);
        anchored.AnchorRestingBody(risingPlayer, new FieldVector(-0.5f, 1.0f), 0);
        PlayerSnapshot moved = Pose(anchored.Sample(), 5);
        Require(MathF.Abs(moved.PositionMeters.X - 6.8f) < 0.001f && MathF.Abs(moved.PositionMeters.Y + 1.7f) < 0.001f &&
            Math.Abs(moved.HeadingRadians - Math.PI / 2) < 1e-6,
            "A resting-body anchor must place the rising player's root under his body.");

        plan.Skip();
        Require(plan.Skipped, "Skip must mark the after-play as skipped.");
        return drop;
    }

    /// <summary>
    /// Verifies GF-21: on a run-play tackle, involved tacklers and nearby engaged defenders go to the ground as part of
    /// the pile cleanly, stay deterministic and velocity-continuous, preserve resting-body anchors, trigger staggered
    /// get-up and walk-off beats (tacklers before carrier), and draw a nearby teammate help-up check.
    /// </summary>
    private static float CheckRunPlayPile()
    {
        MatchSnapshot baseWhistle = Whistle(static (id, p) => id switch
        {
            5 => With(p, position: new FieldPoint(8, 1.5f, 0), velocity: new FieldPoint(4.6f, 0.2f, 0)),
            6 => With(p, position: new FieldPoint(5.0f, 3.4f, 0), velocity: new FieldPoint(1.2f, -0.3f, 0)),
            7 => With(p, position: new FieldPoint(4.2f, 2.1f, 0), velocity: new FieldPoint(2.2f, -0.2f, 0)),
            14 => With(p, position: new FieldPoint(8.8f, 1.0f, 0), velocity: new FieldPoint(-3.8f, 0.9f, 0)),
            15 => With(p, position: new FieldPoint(8.2f, 2.7f, 0), velocity: new FieldPoint(-1.8f, -2.0f, 0)),
            16 => With(p, position: new FieldPoint(14.2f, 1.5f, 0), velocity: new FieldPoint(-7.2f, 0, 0)),
            _ => p
        });
        var contact = new ContactSnapshot(
            [
                new PlayerContactSnapshot(new PlayerId(5), ContactStatus.Downed, 0),
                new PlayerContactSnapshot(new PlayerId(6), ContactStatus.Engaged, 0.6f),
                new PlayerContactSnapshot(new PlayerId(14), ContactStatus.Wrapping, 0.55f),
                new PlayerContactSnapshot(new PlayerId(15), ContactStatus.Engaged, 0.45f)
            ],
            [
                new EngagementSnapshot(new PlayerId(6), new PlayerId(15), EngagementLeverage.Neutral,
                    new SimulationTick(220))
            ])
        {
            Diagnostics = new ContactDiagnostics(
                ContactRepState.Ended,
                new PlayerId(14),
                TackleOutcome.Assisted,
                TackleReason.CarrierDowned,
                5.4f,
                null,
                FumbleReason.None,
                null,
                null,
                ContestOutcome.None)
        };
        MatchSnapshot whistle = new(baseWhistle.MatchId, baseWhistle.Tick, baseWhistle.Players, null, contact);

        // Authority only marks the ball carrier grounded; after-play choreography brings P14 & P15 into the pile.
        AfterPlaySetup setup = Setup(whistle, AfterPlayOutcome.Tackle, grounded: [new PlayerId(5)],
            carrier: new PlayerId(5), receiver: null, defender: null) with
        {
            SpotMeters = new FieldPoint(8, 1.5f, 0),
            YardsGained = 5.5f,
            FirstDown = false
        };
        var plan = new AfterPlayChoreography(setup);
        float drop = SweepContinuity(plan, whistle, "run_play_pile");
        RequireDeterministic(setup);

        var carrier = new PlayerId(5);
        var tackler = new PlayerId(14);
        var assist = new PlayerId(15);
        var pursuer = new PlayerId(16);
        Require(plan.IsInitiallyGrounded(carrier) && plan.IsInPile(carrier),
            "The tackled carrier must be in the pile from the whistle.");
        Require(!plan.IsInitiallyGrounded(tackler) && plan.IsInPile(tackler) && plan.GetUpAt(tackler) >= 0,
            "The primary tackler near the run spot must go to the turf as part of the pile.");
        Require(!plan.IsInitiallyGrounded(assist) && plan.IsInPile(assist) && plan.GetUpAt(assist) >= 0,
            "An involved defender in the contact scrum must join the pile.");
        Require(plan.GetUpAt(pursuer) < 0, "A distant pursuer must stay upright and pull up short.");

        // Pile fall cues emit cleanly in staggered order before get-ups.
        AfterPlayCue tacklerFall = plan.Cues.Single(c => c.Player == tackler && c.Reaction == AfterPlayReaction.PileFall);
        AfterPlayCue assistFall = plan.Cues.Single(c => c.Player == assist && c.Reaction == AfterPlayReaction.PileFall);
        Require(tacklerFall.AtSeconds >= 0 && tacklerFall.AtSeconds < assistFall.AtSeconds &&
                assistFall.AtSeconds < plan.GetUpAt(tackler),
            "Pile defenders must stagger into the pile before starting to get up.");

        // Staggered get-ups: tacklers roll off strictly before the carrier rises.
        float tacklerUp = plan.GetUpAt(tackler);
        float assistUp = plan.GetUpAt(assist);
        float carrierUp = plan.GetUpAt(carrier);
        Require(tacklerUp >= 0.85f && tacklerUp != assistUp && MathF.Max(tacklerUp, assistUp) < carrierUp &&
                carrierUp <= 1.5f,
            $"Pile get-ups must stagger with tacklers before carrier ({tacklerUp:F2}, {assistUp:F2} < {carrierUp:F2}).");

        // Resting-body anchor works for pile-fall tackler as well as initially grounded carrier.
        var anchored = new AfterPlayChoreography(setup);
        anchored.Advance(tacklerUp - 0.005f);
        Require(anchored.Advance(0.05).Any(c => c.Player == tackler && c.Kind == AfterPlayCueKind.GetUp),
            "Pile tackler must receive its GetUp cue.");
        PlayerSnapshot beforeAnchor = Pose(anchored.Sample(), tackler.Value);
        anchored.AnchorRestingBody(tackler, new FieldVector(0.45f, -0.25f), Math.PI / 3);
        PlayerSnapshot afterAnchor = Pose(anchored.Sample(), tackler.Value);
        Require(MathF.Abs(afterAnchor.PositionMeters.X - (beforeAnchor.PositionMeters.X + 0.45f)) < 0.001f &&
                MathF.Abs(afterAnchor.PositionMeters.Y - (beforeAnchor.PositionMeters.Y - 0.25f)) < 0.001f,
            "Resting-body anchor must place the pile tackler's rising root under its fallen body.");

        // Staggered walk-offs after rising & nearby teammate help-up check.
        float beforeHelp = NearestTeammate(plan.SampleAt(0), carrier.Value);
        float afterHelp = NearestTeammate(plan.SampleAt(plan.SettledSeconds), carrier.Value);
        Require(afterHelp < beforeHelp - 1.5f,
            $"A nearby teammate must check in / help up the run-play pile carrier ({beforeHelp:F1} -> {afterHelp:F1} m).");
        return drop;
    }

    /// <summary>
    /// Verifies GF-19 planner choreography: both standing interceptions and fumble recoveries (including grounded
    /// recoverers) cue distinct turnover reactions for the takeaway player, team celebrations and opponent dejection.
    /// </summary>
    private static float CheckTurnoverChoreography()
    {
        MatchSnapshot intWhistle = Whistle(static (id, p) => id switch
        {
            13 => With(p, position: new FieldPoint(12, 3, 0), velocity: new FieldPoint(4.5f, -1.2f, 0)),
            14 => With(p, position: new FieldPoint(14, 5, 0), velocity: new FieldPoint(-2.5f, -0.8f, 0)),
            2 => With(p, position: new FieldPoint(11, 4, 0), velocity: new FieldPoint(2.2f, 0, 0)),
            _ => p
        });
        AfterPlaySetup intSetup = Setup(intWhistle, AfterPlayOutcome.Other, grounded: [],
            carrier: new PlayerId(13), receiver: new PlayerId(2), defender: new PlayerId(13)) with
        {
            PossessionChanged = true,
            Interception = true,
            SpotMeters = new FieldPoint(12, 3, 0)
        };
        var intPlan = new AfterPlayChoreography(intSetup);
        float intDrop = SweepContinuity(intPlan, intWhistle, "interception");
        RequireDeterministic(intSetup);
        Require(intPlan.ReactionFor(new PlayerId(13)) == AfterPlayReaction.CelebrateTurnover,
            "The interceptor must trigger CelebrateTurnover.");
        Require(intPlan.Cues.Any(static c => c.Player.Value == 13 && c.Reaction == AfterPlayReaction.CelebrateTurnover &&
                                             c.AtSeconds > 0.5f),
            "The interceptor celebrates once slowed down.");
        int defCelebrate = Enumerable.Range(12, 11)
            .Count(id => intPlan.ReactionFor(new PlayerId(id)) == AfterPlayReaction.CelebrateTeam);
        int offDejected = Enumerable.Range(1, 11)
            .Count(id => intPlan.ReactionFor(new PlayerId(id)) == AfterPlayReaction.Dejected);
        Require(defCelebrate == 3 && offDejected == 3,
            $"Interception must cue 3 celebrating defenders and 3 dejected offense players (got {defCelebrate}, {offDejected}).");

        MatchSnapshot fumbleWhistle = Whistle(static (id, p) => id switch
        {
            5 => With(p, position: new FieldPoint(6, -1, 0)),
            14 => With(p, position: new FieldPoint(6.6f, -1.3f, 0)),
            _ => p
        });
        AfterPlaySetup fumbleSetup = Setup(fumbleWhistle, AfterPlayOutcome.Tackle, grounded: [new PlayerId(5), new PlayerId(14)],
            carrier: new PlayerId(14), receiver: null, defender: null) with
        {
            PossessionChanged = true,
            Interception = false,
            SpotMeters = new FieldPoint(6.4f, -1.2f, 0)
        };
        var fumblePlan = new AfterPlayChoreography(fumbleSetup);
        float fumbleDrop = SweepContinuity(fumblePlan, fumbleWhistle, "fumble_recovery");
        RequireDeterministic(fumbleSetup);
        Require(fumblePlan.ReactionFor(new PlayerId(14)) == AfterPlayReaction.CelebrateTurnover,
            "A grounded fumble recoverer must trigger CelebrateTurnover after getting up.");
        AfterPlayCue fumbleReact = fumblePlan.Cues.Single(static c => c.Player.Value == 14 && c.Kind == AfterPlayCueKind.React);
        Require(fumbleReact.AtSeconds > fumblePlan.GetUpAt(new PlayerId(14)) + AfterPlayChoreography.GetUpSeconds,
            "The grounded recoverer celebrates only after standing up.");
        return MathF.Max(intDrop, fumbleDrop);
    }

    private static void CheckTurnoverAndReactions(Node3D host)
    {
        var rigActor = new ContactActor(host, new PlayerSnapshot(new EntityId(701), new PlayerId(14), new TeamId(2),
            new FieldPoint(0, 0, 0), FieldPoint.Zero, 0), new Color("#1d4ed8"), allowRig: true, 1.83f, 0.35f, "CB");
        var capActor = new ContactActor(host, new PlayerSnapshot(new EntityId(702), new PlayerId(15), new TeamId(2),
            new FieldPoint(3, 0, 0), FieldPoint.Zero, 0), new Color("#b91c1c"), allowRig: false, 1.83f, 0.35f, "CB");
        try
        {
            Require(rigActor.HasRig, "GF-19 check requires the real M3 rig.");
            Require(rigActor.Clips.Contains(ContactAnimationPlan.CelebrateTurnover),
                "ContactRig must build and expose the CelebrateTurnover clip.");
            Require(rigActor.UnboundClips.Count == 0,
                $"All clips including CelebrateTurnover must bind cleanly (unbound: {string.Join(", ", rigActor.UnboundClips)}).");

            var open = new PlayerContactSnapshot(rigActor.PlayerId, ContactStatus.Open, 1);
            Transform3D rigRoot = rigActor.Root.Transform;

            // Measure hand & root bone behavior on CelebrateTurnover vs Idle/CelebrateScore.
            var player = rigActor.Root.FindChildren("*", "AnimationPlayer", owned: false).OfType<AnimationPlayer>().Single();
            var skeleton = rigActor.Root.FindChildren("*", "Skeleton3D", owned: false).OfType<Skeleton3D>().Single();
            int handR = skeleton.FindBone("HandSocket.R");
            int footL = skeleton.FindBone("Foot.L");
            int footR = skeleton.FindBone("Foot.R");
            int rootBone = skeleton.FindBone("Root");
            Require(handR >= 0 && footL >= 0 && footR >= 0 && rootBone >= 0, "Core rig bones must exist.");

            rigActor.Reset();
            rigActor.UpdateMotion(default, snap: false);
            player.Advance(0.1);
            float idleHandY = skeleton.GetBoneGlobalPose(handR).Origin.Y;

            // One-line hook for GF-16: QueueTurnoverReaction(recoverer, recoveringTeam).
            string? queued = rigActor.QueueTurnoverReaction(true, true);
            Require(queued == ContactAnimationPlan.CelebrateTurnover,
                "QueueTurnoverReaction(true, true) must select CelebrateTurnover.");
            rigActor.AdvanceAnimation(0.4);
            rigActor.ApplyState(open, false, true, null, false, false, 0);
            rigActor.UpdateMotion(default, snap: false);
            Require(rigActor.PlayingClip == ContactAnimationPlan.CelebrateTurnover,
                $"CelebrateTurnover must play after queue delay (playing {rigActor.PlayingClip}).");

            float maxTurnoverHandY = idleHandY;
            float maxFootY = 0f;
            float maxRootMove = 0f;
            for (int step = 0; step < 18; step++)
            {
                rigActor.AdvanceAnimation(0.08);
                player.Advance(0.08);
                maxTurnoverHandY = MathF.Max(maxTurnoverHandY, skeleton.GetBoneGlobalPose(handR).Origin.Y);
                maxFootY = MathF.Max(maxFootY, MathF.Max(
                    skeleton.GetBoneGlobalPose(footL).Origin.Y,
                    skeleton.GetBoneGlobalPose(footR).Origin.Y));
                maxRootMove = MathF.Max(maxRootMove, skeleton.GetBonePosePosition(rootBone).Length());
            }

            Require(maxTurnoverHandY > idleHandY + 0.35f,
                $"CelebrateTurnover must raise the arm dynamically ({idleHandY:F2} -> {maxTurnoverHandY:F2} m).");
            Require(maxFootY < 0.20f, $"CelebrateTurnover must keep cleats grounded (maxFootY={maxFootY:F2}).");
            Require(maxRootMove < 0.005f && rigActor.Root.Transform == rigRoot,
                "CelebrateTurnover must not slide Root bone or actor Root transform.");

            // Direct PlayAfterPlayReaction covers turnover, scorer, teammate & dejected, plus PileFall.
            foreach ((AfterPlayReaction kind, string clip) in new (AfterPlayReaction, string)[]
                     {
                         (AfterPlayReaction.CelebrateScore, ContactAnimationPlan.CelebrateScore),
                         (AfterPlayReaction.CelebrateTeam, ContactAnimationPlan.CelebrateTeam),
                         (AfterPlayReaction.CelebrateTurnover, ContactAnimationPlan.CelebrateTurnover),
                         (AfterPlayReaction.Dejected, ContactAnimationPlan.Dejected)
                     })
            {
                rigActor.Reset();
                Require(rigActor.PlayAfterPlayReaction(kind, 1.8f) == clip && rigActor.PlayingClip == clip,
                    $"Rig must play {kind} via PlayAfterPlayReaction.");
            }

            // PileFall puts standing rig on the turf cleanly, then BeginGetUp restores upright.
            rigActor.Reset();
            Require(rigActor.PlayAfterPlayReaction(AfterPlayReaction.PileFall, 1.0f) == ContactAnimationPlan.FallForward &&
                    rigActor.OnGround, "PileFall must put a standing player onto the ground.");
            rigActor.BeginGetUp(AfterPlayChoreography.GetUpPlaybackScale);
            Require(!rigActor.OnGround && rigActor.LastStartedClip == ContactAnimationPlan.GetUp,
                "BeginGetUp must clear PileFall grounded state and trigger GetUp.");

            // Capsule fallback: QueueTurnoverReaction + QueueScoreReaction + PlayAfterPlayReaction animate capsule cleanly.
            Require(capActor.QueueTurnoverReaction(true, true) == ContactAnimationPlan.CelebrateTurnover,
                "Capsule fallback must queue turnover celebration.");
            capActor.AdvanceAnimation(0.2);
            Require(capActor.ActiveCapsuleReaction == ContactAnimationPlan.CelebrateTurnover,
                "Capsule fallback must enter CelebrateTurnover reaction.");
            capActor.AdvanceAnimation(0.45);
            Transform3D turnXf = capActor.CapsuleVisualTransform;
            Require(turnXf != Transform3D.Identity, "Capsule turnover pose must animate capsule visual transform.");

            capActor.Reset();
            capActor.PlayAfterPlayReaction(AfterPlayReaction.CelebrateScore, 2.3f);
            float maxScoreY = 0f;
            for (int f = 0; f < 10; f++)
            {
                capActor.AdvanceAnimation(0.08);
                maxScoreY = MathF.Max(maxScoreY, capActor.CapsuleVisualTransform.Origin.Y);
            }

            capActor.Reset();
            capActor.PlayAfterPlayReaction(AfterPlayReaction.Dejected, 1.6f);
            capActor.AdvanceAnimation(0.4f);
            Transform3D dejXf = capActor.CapsuleVisualTransform;
            Require(maxScoreY > 0.25f && dejXf.Origin.Y < -0.02f && turnXf != dejXf,
                $"Capsule fallback poses must be distinct (scoreY={maxScoreY:F2}, dejY={dejXf.Origin.Y:F2}).");
            capActor.ReleaseHeldState(cancelReaction: true);
            Require(capActor.ActiveCapsuleReaction is null && capActor.CapsuleVisualTransform == Transform3D.Identity,
                "ReleaseHeldState(cancelReaction: true) must reset capsule reaction transform cleanly.");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_REACTIONS_OK turnover_hand_y={maxTurnoverHandY:F2} cap_score_y={maxScoreY:F2}"));
        }
        finally
        {
            host.RemoveChild(rigActor.Root);
            rigActor.Root.QueueFree();
            host.RemoveChild(capActor.Root);
            capActor.Root.QueueFree();
        }
    }

    private static void CheckPositionBodyTypes(Node3D host)
    {
        const float sameHeight = 1.88f;
        var specs = new (int Id, string Role, float Radius)[]
        {
            (81, "T", 0.44f),
            (82, "DT", 0.43f),
            (83, "LB", 0.40f),
            (84, "TE", 0.39f),
            (85, "RB", 0.35f),
            (86, "QB", 0.36f),
            (87, "K", 0.36f),
            (88, "WR", 0.34f),
            (89, "CB", 0.35f)
        };
        var rigs = new Dictionary<string, ContactActor>(specs.Length);
        var capsules = new Dictionary<string, ContactActor>(specs.Length);
        try
        {
            foreach ((int id, string role, float radius) in specs)
            {
                var snap = new PlayerSnapshot(new EntityId(800 + id), new PlayerId(id), new TeamId(1),
                    new FieldPoint((id - 85) * 1.5f, 0, 0), FieldPoint.Zero, 0);
                var rig = new ContactActor(host, snap, new Color("#166534"), allowRig: true, sameHeight, radius, role);
                rig.SetJerseyNumber(id, roleLabel: role);
                var cap = new ContactActor(host, snap, new Color("#991b1b"), allowRig: false, sameHeight, radius, role);
                cap.SetJerseyNumber(id, roleLabel: role);
                rigs[role] = rig;
                capsules[role] = cap;

                Require(MathF.Abs(rig.CollisionRadius - radius) < 1e-5f &&
                        MathF.Abs(cap.CollisionRadius - radius) < 1e-5f,
                    $"Visual body scaling for {role} must never alter CollisionRadius ({rig.CollisionRadius} != {radius}).");
                Require(MathF.Abs(rig.ModelVisualScale.Y - sameHeight / 1.914f) < 1e-4f &&
                        MathF.Abs(cap.CapsuleVisualScale.Y - sameHeight / 1.85f) < 1e-4f,
                    $"Height scale Y must stay faithful for {role} so feet stay on the turf.");
                Require(rig.JerseyNumber == id && cap.FrontJerseyText == id.ToString(CultureInfo.InvariantCulture),
                    $"Jersey numbers must stay preserved on {role}.");
            }

            // Strict position-group bulk hierarchy on both M3 rig and capsule fallback:
            // OL/DL (heaviest) > LB/TE/RB (athletic/med-heavy) > QB/K (standard) > WR/DB (leaner).
            Require(rigs["T"].ModelVisualScale.X > rigs["DT"].ModelVisualScale.X &&
                    rigs["DT"].ModelVisualScale.X > rigs["LB"].ModelVisualScale.X &&
                    rigs["LB"].ModelVisualScale.X > rigs["QB"].ModelVisualScale.X &&
                    rigs["QB"].ModelVisualScale.X > rigs["CB"].ModelVisualScale.X &&
                    rigs["RB"].ModelVisualScale.X > rigs["CB"].ModelVisualScale.X,
                $"Rig X bulk hierarchy failed (T={rigs["T"].ModelVisualScale.X:F3}, LB={rigs["LB"].ModelVisualScale.X:F3}, " +
                $"RB={rigs["RB"].ModelVisualScale.X:F3}, QB={rigs["QB"].ModelVisualScale.X:F3}, CB={rigs["CB"].ModelVisualScale.X:F3}).");
            Require(capsules["T"].CapsuleVisualScale.X > capsules["LB"].CapsuleVisualScale.X &&
                    capsules["LB"].CapsuleVisualScale.X > capsules["QB"].CapsuleVisualScale.X &&
                    capsules["QB"].CapsuleVisualScale.X > capsules["WR"].CapsuleVisualScale.X &&
                    capsules["RB"].CapsuleVisualScale.X > capsules["CB"].CapsuleVisualScale.X,
                "Capsule fallback bulk hierarchy must mirror position groups cleanly.");

            // Check authored Heavy / Lean blend shapes reflect position group.
            MeshInstance3D tMesh = rigs["T"].Root.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>()
                .First(m => m.FindBlendShapeByName("Heavy") >= 0);
            MeshInstance3D wrMesh = rigs["WR"].Root.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>()
                .First(m => m.FindBlendShapeByName("Lean") >= 0);
            Require(tMesh.GetBlendShapeValue(tMesh.FindBlendShapeByName("Heavy")) > 0.7f &&
                    wrMesh.GetBlendShapeValue(wrMesh.FindBlendShapeByName("Lean")) > 0.4f,
                "Author blend shapes Heavy (lineman) and Lean (receiver) must be applied by position group.");

            // Role change via SetJerseyNumber updates visual bulk without altering CollisionRadius or Root.
            Transform3D beforeRoot = rigs["QB"].Root.Transform;
            float beforeWidth = rigs["QB"].ModelVisualScale.X;
            rigs["QB"].SetJerseyNumber(65, roleLabel: "G");
            Require(rigs["QB"].ModelVisualScale.X > beforeWidth + 0.05f &&
                    MathF.Abs(rigs["QB"].CollisionRadius - 0.36f) < 1e-5f &&
                    rigs["QB"].Root.Transform == beforeRoot,
                "Role reassignment must update visual bulk while preserving CollisionRadius and Root.");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_BODY_TYPES_OK ol_x={rigs["T"].ModelVisualScale.X:F3} lb_x={rigs["LB"].ModelVisualScale.X:F3} " +
                $"qb_x={rigs["K"].ModelVisualScale.X:F3} wr_x={rigs["WR"].ModelVisualScale.X:F3}"));
        }
        finally
        {
            foreach (ContactActor actor in rigs.Values.Concat(capsules.Values))
            {
                host.RemoveChild(actor.Root);
                actor.Root.QueueFree();
            }
        }
    }

    private static float CheckTouchdown()
    {
        MatchSnapshot whistle = Whistle(static (id, p) => id switch
        {
            2 => With(p, position: new FieldPoint(47, 4, 0), velocity: new FieldPoint(8.5f, 0.4f, 0)),
            3 => With(p, position: new FieldPoint(38, 10, 0), velocity: new FieldPoint(6f, -1f, 0)),
            13 => With(p, position: new FieldPoint(44, 5, 0), velocity: new FieldPoint(8f, 0, 0)),
            _ => p
        });
        AfterPlaySetup setup = Setup(whistle, AfterPlayOutcome.Touchdown, grounded: [], carrier: new PlayerId(2),
            receiver: null, defender: null) with
        { OffenseScored = true, SpotMeters = new FieldPoint(48, 4, 0) };
        var plan = new AfterPlayChoreography(setup);
        float drop = SweepContinuity(plan, whistle, "touchdown");
        RequireDeterministic(setup);

        Require(plan.ReactionFor(new PlayerId(2)) == AfterPlayReaction.CelebrateScore,
            "The scorer must celebrate in the end zone.");
        AfterPlayCue scorerCue = plan.Cues.Single(static cue => cue.Player.Value == 2);
        Require(scorerCue.AtSeconds > 1.0f && Speed(Pose(plan.SampleAt(scorerCue.AtSeconds), 2)) < 0.05f,
            "The scorer celebrates once he has pulled up, not while sprinting.");
        float start = FieldPoint.Distance(Pose(plan.SampleAt(1.0f), 3).PositionMeters, Pose(plan.SampleAt(1.0f), 2).PositionMeters);
        float end = FieldPoint.Distance(Pose(plan.SampleAt(2.8f), 3).PositionMeters, Pose(plan.SampleAt(2.8f), 2).PositionMeters);
        Require(end < start - 3f && plan.ReactionFor(new PlayerId(3)) == AfterPlayReaction.CelebrateTeam,
            $"A nearby teammate must run over to the scorer and join in ({start:F1} -> {end:F1} m).");
        AfterPlayCue teammateCue = plan.Cues.Single(static cue => cue.Player.Value == 3);
        MatchSnapshot arrival = plan.SampleAt(teammateCue.AtSeconds);
        float ring = FieldPoint.Distance(Pose(arrival, 2).PositionMeters, Pose(arrival, 3).PositionMeters);
        Require(ring is >= 1.8f and <= 2.5f && Speed(Pose(arrival, 3)) < 0.05f,
            $"The teammate must reach the scorer's group and finish slowing before celebrating ({ring:F1} m).");
        Require(teammateCue.AtSeconds > scorerCue.AtSeconds && teammateCue.HoldSeconds >= 1.3f &&
            teammateCue.AtSeconds + teammateCue.HoldSeconds <= plan.SettledSeconds,
            "The scorer leads the celebration and the teammate's reaction fits before the next setup.");
        var longScore = new AfterPlayChoreography(setup with { YardsGained = 55 });
        Require(longScore.ReactionFor(new PlayerId(3)) == AfterPlayReaction.None,
            "A distant teammate must not sprint to the scorer after a long touchdown.");
        var tackledScore = new AfterPlayChoreography(setup with { Grounded = [new PlayerId(2)] });
        AfterPlayCue tackledReaction = tackledScore.Cues.Single(static cue =>
            cue.Player.Value == 2 && cue.Reaction == AfterPlayReaction.CelebrateScore);
        Require(tackledScore.IsInitiallyGrounded(new PlayerId(2)) &&
            FieldPoint.Distance(Pose(tackledScore.SampleAt(0.4f), 2).PositionMeters, Pose(whistle, 2).PositionMeters) < 0.01f &&
            tackledReaction.AtSeconds >= tackledScore.GetUpAt(new PlayerId(2)) + AfterPlayChoreography.GetUpSeconds,
            "A tackled scorer stays down, gets up in place, then celebrates.");
        int dejected = Enumerable.Range(12, 11).Count(id => plan.ReactionFor(new PlayerId(id)) == AfterPlayReaction.Dejected);
        Require(dejected == 3, $"The three nearest defenders must react to the score (found {dejected}).");
        return drop;
    }

    /// <summary>The huddle jog continues the after-play walk velocity and still lands exactly on the huddle.</summary>
    private static void CheckHuddleCarry()
    {
        MatchSnapshot walking = Whistle(static (id, p) => With(p, velocity: new FieldPoint(-1.5f, 0.3f, 0)));
        MatchSnapshot target = Whistle(static (id, p) => With(p, position: p.PositionMeters + new FieldPoint(-6, 0, 0), velocity: FieldPoint.Zero));
        var carry = new ExhibitionHuddleTransition(walking, target, 1.6f, Transform3D.Identity, breaking: false,
            carryStartVelocity: true);
        MatchSnapshot first = carry.Sample();
        Require(first.Players.Zip(walking.Players).All(static pair =>
                FieldPoint.Distance(pair.First.PositionMeters, pair.Second.PositionMeters) < 1e-4f &&
                FieldPoint.Distance(pair.First.VelocityMetersPerSecond, pair.Second.VelocityMetersPerSecond) < 1e-3f),
            "The huddle jog must start exactly at the after-play pose and velocity.");
        carry.Advance(3);
        Require(carry.Complete && carry.Sample().Players.SequenceEqual(target.Players),
            "The huddle jog must still land exactly on the huddle.");

        MatchSnapshot distant = Whistle(static (_, p) => With(p,
            position: p.PositionMeters + new FieldPoint(98, 12, 0), velocity: FieldPoint.Zero));
        float gatherSpeed = CheckTransitionSpeed(new ExhibitionHuddleTransition(walking, distant, 3f,
            Transform3D.Identity, breaking: false, carryStartVelocity: true));
        float breakSpeed = CheckTransitionSpeed(new ExhibitionHuddleTransition(walking, target, 0.35f,
            Transform3D.Identity, breaking: true, carryStartVelocity: true));
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_HUDDLE_SPEED_OK gather_mps={gatherSpeed:F3} break_mps={breakSpeed:F3}"));
    }

    private static float CheckTransitionSpeed(ExhibitionHuddleTransition transition)
    {
        float peak = 0;
        MatchSnapshot previous = transition.Sample();
        for (int frame = 0; frame < 1800 && !transition.Complete; frame++)
        {
            transition.Advance(Frame);
            MatchSnapshot current = transition.Sample();
            peak = Math.Max(peak, MaxPoseStep(previous, current) / Frame);
            Require(current.Players.All(static p => Speed(p) <= 9.5f), "Huddle pose velocity exceeded the speed cap.");
            previous = current;
        }

        Require(transition.Complete && peak <= 9.5f, $"Huddle positions must settle at a capped pace (peak={peak:F3} m/s).");
        return peak;
    }

    private static float MaxPoseStep(MatchSnapshot previous, MatchSnapshot current) =>
        previous.Players.Zip(current.Players).Max(static pair =>
            FieldPoint.Distance(pair.First.PositionMeters, pair.Second.PositionMeters));

    private static void CheckExhibitionHandOff(Node3D host, bool snapOnly = false)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        // Seed 56 has a touchdown caught in the end zone and a pass that sails out, both within its first minute or so.
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 56,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            bool flowed = false;
            bool keyboardSkip = false;
            bool gamepadSkip = false;
            bool scoringCatch = false;
            bool outOfBounds = false;
            int rose = 0;
            float maxRootDrop = 0;
            for (int tick = 0; tick < 40000 &&
                !(flowed && keyboardSkip && gamepadSkip && scoringCatch && outOfBounds); tick++)
            {
                ExhibitionSnapshot snap = controller.Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.Final)
                {
                    break;
                }

                if (snap.Phase == ExhibitionPhase.Halftime)
                {
                    controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AdvancePhase);
                }

                bool scrimmage = snap.Phase == ExhibitionPhase.LivePlay && !snap.DownDistance.IsKickoff &&
                    snap.KickLive is null && snap.ActivePlaySnapshot is not null;
                ExhibitionCommit commit = scrimmage
                    ? controller.AdvanceOneTickPresentingForCheck()
                    : controller.AdvanceOneAuthoritativeTick();
                if (controller.IsPresentingKickForCheck)
                {
                    controller.AdvanceOneAuthoritativeTick();
                    continue;
                }

                if (scrimmage && commit.After.Phase == ExhibitionPhase.LivePlay)
                {
                    controller.PresentActivePlay(Frame);
                }

                if (commit.Before.Phase != ExhibitionPhase.LivePlay || commit.After.Phase != ExhibitionPhase.DeadBall ||
                    controller.AfterPlayForCheck is not { } afterPlay)
                {
                    continue;
                }

                if (!scoringCatch && afterPlay.Outcome == AfterPlayOutcome.Touchdown &&
                    afterPlay.Whistle.Passing?.Ball.Owner is { } scorer && !afterPlay.IsInitiallyGrounded(scorer) &&
                    snap.ActivePlaySnapshot?.Passing?.Ball.Phase == BallPhase.InFlight &&
                    Speed(Pose(snap.ActivePlaySnapshot, scorer.Value)) > 2f)
                {
                    VerifyScoringCatch(controller, afterPlay, scorer);
                    VerifyTryKickoffHandOff(controller);
                    scoringCatch = true;
                    continue;
                }

                PassOutcome passOutcome = afterPlay.Whistle.Passing?.Diagnostics.Outcome ?? PassOutcome.None;
                if (!outOfBounds && passOutcome == PassOutcome.OutOfBounds &&
                    afterPlay.Whistle.Passing!.Ball.PositionMeters.Z > 1f)
                {
                    VerifyOutOfBoundsPass(controller, afterPlay);
                    outOfBounds = true;
                    continue;
                }

                bool tackle = afterPlay.Cues.Any(static cue => cue.Kind == AfterPlayCueKind.GetUp);
                if (!flowed && tackle)
                {
                    (rose, maxRootDrop) = VerifyPresentedAfterPlay(controller, afterPlay);
                    flowed = VerifyHandOffToHuddle(controller);
                    if (flowed && snapOnly)
                    {
                        VerifyQueuedSnap(controller);
                        return;
                    }
                }
                else if (flowed && !keyboardSkip)
                {
                    keyboardSkip = VerifySkip(controller, afterPlay, duringWhistle: true);
                }
                else if (flowed && !gamepadSkip)
                {
                    gamepadSkip = VerifySkip(controller, afterPlay, duringWhistle: false);
                }
            }

            Require(scoringCatch && outOfBounds,
                $"Seeded exhibition must present a scoring catch and an airborne out-of-bounds pass " +
                $"(score={scoringCatch}, out={outOfBounds}).");
            Require(flowed, "A seeded exhibition must present a tackle after-play that flows into the huddle.");
            Require(keyboardSkip && gamepadSkip, "The after-play must support Enter at the whistle and A during the hold.");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_AFTER_PLAY_HANDOFF_OK rose={rose} max_root_drop_per_frame={maxRootDrop:F3} skip=keyboard+gamepad"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static void VerifyQueuedSnap(ExhibitionController controller)
    {
        controller.PresentHuddleBreakForCheck = true;
        try
        {
            // Finish the gather without advancing the seeded match or allowing the AI to choose early.
            for (int frame = 0; frame < 240; frame++)
            {
                controller.PresentActivePlay(Frame);
            }

            for (int tick = 0; tick < 120 && !controller.IsHuddleBreakForCheck; tick++)
            {
                controller.AdvanceOneTickPresentingForCheck();
            }

            Require(controller.IsHuddleBreakForCheck && controller.HuddlePoseForCheck is not null,
                "The seeded selection must start a huddle break.");
            controller.PresentActivePlay(Frame);
            MatchSnapshot previous = controller.HuddlePoseForCheck!;
            Require(controller.TrySubmitGameCommand(controller.Match.Snapshot.Possession, ExhibitionCommandKind.Snap),
                "The snap input should be queued during a break.");
            ExhibitionCommit waiting = controller.AdvanceOneTickPresentingForCheck();
            Require(waiting.After.Phase == ExhibitionPhase.PreSnap, "A queued snap must wait for the break.");
            float peak = 0;
            for (int frame = 0; frame < 240 && controller.IsHuddleBreakForCheck; frame++)
            {
                // Drive presentation separately so the AI's independently scheduled snap cannot mask this input.
                controller.PresentActivePlay(Frame);
                MatchSnapshot current = controller.HuddlePoseForCheck ?? waiting.After.ActivePlaySnapshot!;
                peak = Math.Max(peak, MaxPoseStep(previous, current));
                previous = current;
            }

            Require(!controller.IsHuddleBreakForCheck && peak <= 0.35f,
                $"A mid-break snap must let the actors finish their paths (peak={peak:F3} m).");
            Require(controller.AdvanceOneTickPresentingForCheck().After.Phase == ExhibitionPhase.LivePlay,
                "The queued snap must reach authority on the first tick after the team is set.");
            GD.Print(string.Create(CultureInfo.InvariantCulture, $"OPENGRIDIRON_QUEUED_SNAP_OK peak_step_m={peak:F3}"));
        }
        finally
        {
            controller.PresentHuddleBreakForCheck = false;
        }
    }

    private static void VerifyScoringCatch(ExhibitionController controller, AfterPlayChoreography plan, PlayerId scorer)
    {
        ContactActor actor = controller.ActivePlayActorsForCheck[scorer];
        Require(Speed(Pose(plan.Whistle, scorer.Value)) < 0.05f,
            "The scoring catch fixture must exercise the committed velocity reset.");
        Vector3 start = actor.Root.Position;
        for (int frame = 0; frame < 24; frame++)
        {
            controller._Process(Frame);
        }

        float carry = actor.Root.Position.DistanceTo(start);
        Require(carry > 0.6f && controller.Match.Snapshot.Phase == ExhibitionPhase.DeadBall &&
            controller.AfterPlayForCheck == plan,
            $"An upright receiver must finish the scoring stride in the presented whistle ({carry:F2} m).");
        bool celebrated = false;
        for (int frame = 0; frame < 360 && !plan.Settled; frame++)
        {
            controller._Process(Frame);
            celebrated |= actor.LastStartedClip == ContactAnimationPlan.CelebrateScore;
        }

        Require(celebrated && plan.Settled && controller.Match.Snapshot.DownDistance.IsTryAttempt &&
            controller.Match.Snapshot.LastRuling?.ScoringKind == ScoringKind.Touchdown,
            "The scored play must celebrate through the try transition with the authoritative touchdown ruling.");
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_SCORE_FOLLOW_THROUGH_OK coast_m={carry:F2} settled_s={plan.ElapsedSeconds:F2}"));
    }

    private static void VerifyTryKickoffHandOff(ExhibitionController controller)
    {
        for (int frame = 0; frame < 360 && controller.Match.Snapshot.Phase != ExhibitionPhase.PlaySelection; frame++)
        {
            controller._Process(Frame);
        }

        ExhibitionSnapshot selection = controller.Match.Snapshot;
        Require(selection.Phase == ExhibitionPhase.PlaySelection && selection.DownDistance.IsTryAttempt &&
            controller.TrySubmitGameCommand(selection.Possession, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-inside-zone"), "The scoring fixture must call a scrimmage try.");
        AfterPlayChoreography? tryPlan = null;
        ExhibitionPhase? previousPhase = null;
        var phases = new List<string>();
        for (int frame = 0; frame < 1200; frame++)
        {
            if (controller.Match.Snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap or
                ExhibitionPhase.LivePlay)
            {
                controller.AdvanceOneTickPresentingForCheck();
            }
            else
            {
                controller._Process(Frame);
            }

            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (previousPhase != snap.Phase)
            {
                phases.Add($"{snap.Phase}/{snap.SelectedOffensePlayId}/{controller.AfterPlayForCheck?.Outcome}");
                previousPhase = snap.Phase;
            }

            if (snap.Phase == ExhibitionPhase.DeadBall && snap.DownDistance.IsTryAttempt)
            {
                tryPlan = controller.AfterPlayForCheck;
            }

            if (snap is { Phase: ExhibitionPhase.BetweenPlays, DownDistance.IsKickoff: true })
            {
                Require(tryPlan is not null && controller.AfterPlayForCheck == tryPlan,
                    $"The committed kickoff must retain the scrimmage try's after-play ({string.Join(", ", phases)}).");
                if (tryPlan!.Settled)
                {
                    GD.Print("OPENGRIDIRON_TRY_KICKOFF_HANDOFF_OK after_play_settled=True");
                    return;
                }
            }
        }

        throw new InvalidOperationException("The scrimmage try did not present through the kickoff ruling.");
    }

    private static void VerifyOutOfBoundsPass(ExhibitionController controller, AfterPlayChoreography plan)
    {
        BallSnapshot ruled = plan.Whistle.Passing!.Ball;
        float turf = FootballProperties.Reference.RadiusMeters;
        Vector3 initial = controller.BallVisualPositionForCheck ?? throw new InvalidOperationException("No ball visual.");
        Require(ruled.Phase == BallPhase.Dead && ruled.VelocityMetersPerSecond == FieldPoint.Zero &&
            initial.DistanceTo(PracticeField.Point(ruled.PositionMeters)) < 0.01f && plan.BallStillMoving,
            "The ball continuation must start at the exact authoritative dead-ball point.");
        bool reachedTurf = false;
        float rise = 0f;
        Vector3 last = initial;
        for (int frame = 0; frame < 370 && plan.BallStillMoving; frame++)
        {
            controller._Process(Frame);
            Vector3 current = controller.BallVisualPositionForCheck ?? last;
            Require(controller.AfterPlayForCheck == plan && current.Y >= turf - 0.001f &&
                current.DistanceTo(last) < 1f, "The presentation must advance the ball without a jump or sinking below turf.");
            reachedTurf |= current.Y < turf + 0.045f;
            if (reachedTurf)
            {
                rise = MathF.Max(rise, current.Y - turf);
            }

            last = current;
        }

        Require(reachedTurf && rise > 0.08f && !plan.BallStillMoving && last.Y < turf + 0.01f &&
            plan.ElapsedSeconds <= 6.1f && plan.Whistle.Passing.Ball == ruled,
            $"The dead ball must land, rebound and settle while the ruling stays fixed (bounce={rise:F2} m).");
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_OUT_OF_BOUNDS_PASS_BOUNCE_OK start_m={initial.Y:F2} bounce_m={rise:F2} settle_s={plan.ElapsedSeconds:F2}"));
    }

    /// <summary>
    /// Frames the presented after-play at 60 Hz: roots never teleport or snap from a run to a stand, downed players
    /// rise with the get-up clip where their bodies lie, and everyone is upright when it settles.
    /// </summary>
    private static (int Rose, float MaxDrop) VerifyPresentedAfterPlay(ExhibitionController controller,
        AfterPlayChoreography afterPlay)
    {
        IReadOnlyDictionary<PlayerId, ContactActor> actors = controller.ActivePlayActorsForCheck;
        Require(actors.Count == 22, "The after-play needs the 22 presented actors.");
        var grounded = actors.Keys.Where(id => afterPlay.GetUpAt(id) >= 0).ToHashSet();
        var initiallyGrounded = grounded.Where(afterPlay.IsInitiallyGrounded).ToHashSet();
        Require(grounded.Count > 0 && initiallyGrounded.All(id => actors[id].OnGround),
            "Players the presentation tackle put on the turf must start the after-play on the ground.");
        var last = actors.ToDictionary(static pair => pair.Key, static pair => pair.Value.Root.Position);
        var lastSpeed = actors.Keys.ToDictionary(static id => id, static _ => -1f);
        var wasDown = actors.ToDictionary(static pair => pair.Key, static pair => pair.Value.OnGround);
        var wentDown = grounded.ToDictionary(static id => id, id => actors[id].OnGround);
        var restingOffsets = new Dictionary<PlayerId, Vector3>();
        float maxDrop = 0;
        int rose = 0;
        int frames = (int)MathF.Ceiling((afterPlay.SettledSeconds + 0.25f) / Frame);
        for (int frame = 0; frame < frames; frame++)
        {
            foreach (PlayerId id in grounded)
            {
                if (actors[id].OnGround)
                {
                    wentDown[id] = true;
                    restingOffsets[id] = actors[id].RestingBody().Offset;
                }
            }

            controller.PresentActivePlay(Frame);
            foreach ((PlayerId id, ContactActor actor) in actors)
            {
                Vector3 position = actor.Root.Position;
                Vector3 step = position - last[id];
                step.Y = 0;
                bool roseNow = wasDown[id] && !actor.OnGround;
                wasDown[id] = actor.OnGround;
                if (roseNow)
                {
                    // The root moves under the resting body on the get-up frame; the body itself stays put.
                    Require(grounded.Contains(id) && restingOffsets.ContainsKey(id),
                        $"P{id.Value} rose without a planned get-up.");
                    Vector3 expected = restingOffsets[id];
                    Require(step.DistanceTo(expected) < 0.05f && actor.ContactVisualTransform == Transform3D.Identity,
                        $"P{id.Value} must rise where his body lies (root step {step}, resting offset {expected}).");
                    Require(ContactAnimationPlan.IsGetUp(actor.LastStartedClip) || !actor.HasRig,
                        $"P{id.Value} must play the get-up clip, found {actor.LastStartedClip ?? "none"}.");
                    rose++;
                    lastSpeed[id] = 0;
                    last[id] = position;
                    continue;
                }

                float speed = step.Length() / Frame;
                Require(speed < 11.5f, $"P{id.Value} must not teleport after the whistle ({speed:F1} m/s implied).");
                if (lastSpeed[id] >= 0)
                {
                    float drop = lastSpeed[id] - speed;
                    maxDrop = MathF.Max(maxDrop, drop);
                    Require(drop <= MaxSpeedDropPerFrame + 0.05f,
                        $"P{id.Value} must decelerate over several frames, not stop at once ({lastSpeed[id]:F2} -> {speed:F2} m/s).");
                }

                lastSpeed[id] = speed;
                last[id] = position;
            }
        }

        Require(afterPlay.Settled, "The presented after-play must settle inside its window.");
        Require(grounded.All(id => wentDown[id]),
            "Every player assigned to the pile must go down onto the turf before rising.");
        Require(actors.Values.All(static actor => !actor.OnGround && !actor.InPhysicsTackle),
            "Every downed player must be back on his feet when the after-play settles.");
        Require(rose == grounded.Count, $"Every downed player must rise exactly once ({rose}/{grounded.Count}).");
        return (rose, maxDrop);
    }

    /// <summary>The next committed huddle takes over from the after-play poses without a teleport.</summary>
    private static bool VerifyHandOffToHuddle(ExhibitionController controller)
    {
        IReadOnlyDictionary<PlayerId, ContactActor> actors = controller.ActivePlayActorsForCheck;
        var before = actors.ToDictionary(static pair => pair.Key, static pair => pair.Value.Root.Position);
        MatchSnapshot? handOffPose = null;
        for (int tick = 0; tick < 600; tick++)
        {
            ExhibitionPhase phase = controller.Match.Snapshot.Phase;
            if (phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap or ExhibitionPhase.Halftime or
                ExhibitionPhase.Final || controller.Match.Snapshot.DownDistance.IsKickoff)
            {
                break;
            }

            handOffPose = controller.AfterPlayPoseForCheck;
            controller.AdvanceOneTickPresentingForCheck();
        }

        if (!controller.IsHuddleGatherForCheck)
        {
            // A quarter end, kickoff or no-huddle snap took over instead; the after-play must be gone regardless.
            Require(controller.AfterPlayForCheck is null || controller.Match.Snapshot.Phase is not
                (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap),
                "The after-play must be discarded once the next play's presentation takes over.");
            return false;
        }

        Require(controller.AfterPlayForCheck is null, "The huddle gather must discard the after-play.");
        foreach ((PlayerId id, ContactActor actor) in actors)
        {
            Require(actor.Root.Position.DistanceTo(before[id]) < 0.02f,
                $"P{id.Value} must start the huddle jog where the after-play left him (moved {actor.Root.Position.DistanceTo(before[id]):F2} m).");
            Require(!actor.OnGround, $"P{id.Value} must be upright in the huddle jog.");
        }

        // Compare the first huddle pose while it still carries the after-play walking velocity.
        Require(handOffPose is not null && controller.HuddlePoseForCheck is { } huddle &&
            huddle.Players.Zip(handOffPose.Players).All(static pair =>
                FieldPoint.Distance(pair.First.PositionMeters, pair.Second.PositionMeters) < 1e-3f &&
                FieldPoint.Distance(pair.First.VelocityMetersPerSecond, pair.Second.VelocityMetersPerSecond) < 1e-3f),
            "The huddle jog must continue each player's after-play pose and velocity.");
        return true;
    }

    /// <summary>Skips from the whistle or after the ruling using the normal input handlers.</summary>
    private static bool VerifySkip(ExhibitionController controller, AfterPlayChoreography afterPlay,
        bool duringWhistle)
    {
        if (duringWhistle)
        {
            controller._Process(Frame);
            Require(controller.FinishSecondsForCheck > 0, "The whistle beat must be running before the skip.");
            controller.HandleInputForCheck(new InputEventKey { PhysicalKeycode = Key.Enter, Pressed = true });
        }
        else
        {
            for (int frame = 0; frame < 120 && controller.FinishSecondsForCheck > 0; frame++)
            {
                controller._Process(Frame);
            }

            controller.AdvanceOneTickPresentingForCheck();
            if (controller.Match.Snapshot.Phase != ExhibitionPhase.BetweenPlays ||
                controller.AfterPlayForCheck != afterPlay)
            {
                return false;
            }

            Require(controller.PhaseHoldSecondsForCheck > 0, "The between-play hold must be running before the skip.");
            controller.HandleInputForCheck(new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true });
        }

        Require(afterPlay.Skipped && controller.FinishSecondsForCheck == 0 && controller.PhaseHoldSecondsForCheck == 0,
            "Skip must release both presentation holds.");
        float elapsed = afterPlay.ElapsedSeconds;
        controller.PresentActivePlay(Frame);
        Require(afterPlay.ElapsedSeconds == elapsed, "Skip must stop presentation cues immediately.");
        for (int tick = 0; tick < 600; tick++)
        {
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.BetweenPlays)
            {
                Require(controller.PhaseHoldSecondsForCheck == 0, "A skipped after-play must not hold the between-play beat.");
            }

            if (snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap or ExhibitionPhase.Halftime or
                ExhibitionPhase.Final || snap.DownDistance.IsKickoff)
            {
                break;
            }

            controller.AdvanceOneTickPresentingForCheck();
        }

        if (controller.Match.Snapshot.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap))
        {
            return false;
        }

        Require(controller.AfterPlayForCheck is null, "The skipped after-play must be discarded at the next play.");
        Require(controller.ActivePlayActorsForCheck.Values.All(static actor => !actor.OnGround),
            "A skip must still stand every player up for the huddle.");
        return true;
    }

    private static float SweepContinuity(AfterPlayChoreography plan, MatchSnapshot whistle, string label)
    {
        MatchSnapshot first = plan.SampleAt(0);
        for (int i = 0; i < whistle.Players.Count; i++)
        {
            PlayerSnapshot at = first.Players[i];
            PlayerSnapshot committed = whistle.Players[i];
            bool down = plan.GetUpAt(committed.PlayerId) >= 0;
            Require(FieldPoint.Distance(at.PositionMeters, committed.PositionMeters) < 1e-4f,
                $"{label}: P{committed.PlayerId.Value} must start the after-play at his committed whistle position.");
            Require(Math.Abs(FieldCoordinates.NormalizeHeadingRadians(at.HeadingRadians - committed.HeadingRadians)) < 1e-6,
                $"{label}: P{committed.PlayerId.Value} must carry his committed facing through the whistle.");
            Require(down || FieldPoint.Distance(at.VelocityMetersPerSecond, committed.VelocityMetersPerSecond) < 1e-3f ||
                Speed(committed) < 0.3f,
                $"{label}: P{committed.PlayerId.Value} must carry his committed velocity through the whistle.");
        }

        float maxDrop = 0;
        MatchSnapshot previous = first;
        float end = plan.SettledSeconds + 0.6f;
        for (float t = Frame; t <= end; t += Frame)
        {
            MatchSnapshot current = plan.SampleAt(t);
            for (int i = 0; i < current.Players.Count; i++)
            {
                PlayerSnapshot a = previous.Players[i];
                PlayerSnapshot b = current.Players[i];
                float drop = Speed(a) - Speed(b);
                maxDrop = MathF.Max(maxDrop, drop);
                Require(drop <= MaxSpeedDropPerFrame,
                    $"{label}: P{b.PlayerId.Value} drops {drop:F2} m/s in one frame at t={t:F2}s.");
                float implied = FieldPoint.Distance(a.PositionMeters, b.PositionMeters) / Frame;
                Require(implied <= MathF.Max(Speed(a), Speed(b)) + 0.5f,
                    $"{label}: P{b.PlayerId.Value} jumps {implied:F1} m/s worth of distance at t={t:F2}s.");
                Require(float.IsFinite(b.PositionMeters.X) && float.IsFinite(b.PositionMeters.Y) &&
                    double.IsFinite(b.HeadingRadians), $"{label}: P{b.PlayerId.Value} pose must stay finite.");
            }

            previous = current;
        }

        foreach (PlayerSnapshot player in whistle.Players)
        {
            float rise = plan.GetUpAt(player.PlayerId);
            Require(rise < 0 || rise + AfterPlayChoreography.GetUpSeconds <= plan.SettledSeconds + 1e-4f,
                $"{label}: P{player.PlayerId.Value} must be upright when the after-play settles.");
        }

        float cap = plan.Outcome == AfterPlayOutcome.Touchdown
            ? AfterPlayChoreography.MaxTouchdownSeconds : AfterPlayChoreography.MaxSettleSeconds;
        Require(plan.SettledSeconds > 0.3f && plan.SettledSeconds <= cap,
            $"{label}: the after-play window must stay within the between-play pace ({plan.SettledSeconds:F2}s).");
        return maxDrop;
    }

    private static void RequireDeterministic(AfterPlaySetup setup)
    {
        var a = new AfterPlayChoreography(setup);
        var b = new AfterPlayChoreography(setup);
        Require(a.Cues.SequenceEqual(b.Cues), "The after-play cues must be deterministic per play.");
        for (int frame = 0; frame < 180; frame++)
        {
            a.Advance(Frame);
            b.Advance(Frame);
            Require(a.Sample().Players.SequenceEqual(b.Sample().Players), "The after-play poses must be deterministic per play.");
        }
    }

    private static AfterPlaySetup Setup(MatchSnapshot whistle, AfterPlayOutcome outcome, PlayerId[] grounded,
        PlayerId? carrier, PlayerId? receiver, PlayerId? defender) =>
        new(whistle, 11, outcome, new FieldPoint(0, 0, 0), 1, PossessionChanged: false, FirstDown: false,
            YardsGained: 0, OffenseScored: true, carrier, receiver, defender, Interception: false, grounded, Seed: 4242);

    /// <summary>A spread 11v11 whistle snapshot, offense 1–11 facing +X and defense 12–22 facing −X.</summary>
    private static MatchSnapshot Whistle(Func<int, PlayerSnapshot, PlayerSnapshot> edit)
    {
        var players = new PlayerSnapshot[22];
        for (int i = 0; i < 22; i++)
        {
            int id = i + 1;
            bool offense = id <= 11;
            int slot = offense ? i : i - 11;
            var basePose = new PlayerSnapshot(new EntityId(100 + id), new PlayerId(id), new TeamId(offense ? 1 : 2),
                new FieldPoint(offense ? -2 - slot % 3 : 3 + slot % 4, -12 + slot * 2.3f, 0),
                new FieldPoint(offense ? 1.2f : -1f, 0.1f * (slot - 5), 0), offense ? 0 : -Math.PI);
            players[i] = edit(id, basePose);
        }

        return new MatchSnapshot(new MatchId(9), new SimulationTick(240), players);
    }

    private static PlayerSnapshot With(PlayerSnapshot p, FieldPoint? position = null, FieldPoint? velocity = null) =>
        new(p.EntityId, p.PlayerId, p.TeamId, position ?? p.PositionMeters, velocity ?? p.VelocityMetersPerSecond,
            p.HeadingRadians);

    private static PlayerSnapshot Pose(MatchSnapshot snapshot, int id) =>
        snapshot.Players.First(player => player.PlayerId.Value == id);

    private static float Speed(PlayerSnapshot player) =>
        new FieldVector(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y).Length();

    private static float NearestTeammate(MatchSnapshot snapshot, int carrier)
    {
        PlayerSnapshot target = Pose(snapshot, carrier);
        return snapshot.Players.Where(p => p.PlayerId.Value <= 11 && p.PlayerId.Value != carrier)
            .Min(p => FieldPoint.Distance(p.PositionMeters, target.PositionMeters));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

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
        float tackleDrop = CheckTackle();
        float scoreDrop = CheckTouchdown();
        CheckHuddleCarry();
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_AFTER_PLAY_PLANNER_OK max_drop_per_frame={MathF.Max(incompleteDrop, MathF.Max(tackleDrop, scoreDrop)):F3}"));
        CheckExhibitionHandOff(host);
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
    }

    private static void CheckExhibitionHandOff(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 77,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            bool flowed = false;
            bool keyboardSkip = false;
            bool gamepadSkip = false;
            int rose = 0;
            float maxRootDrop = 0;
            for (int tick = 0; tick < 40000 && !(flowed && keyboardSkip && gamepadSkip); tick++)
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

                bool tackle = afterPlay.Cues.Any(static cue => cue.Kind == AfterPlayCueKind.GetUp);
                if (!flowed && tackle)
                {
                    (rose, maxRootDrop) = VerifyPresentedAfterPlay(controller, afterPlay);
                    flowed = VerifyHandOffToHuddle(controller);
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
        Require(grounded.Count > 0 && grounded.All(id => actors[id].OnGround),
            "Players the presentation tackle put on the turf must start the after-play on the ground.");
        var last = actors.ToDictionary(static pair => pair.Key, static pair => pair.Value.Root.Position);
        var lastSpeed = actors.Keys.ToDictionary(static id => id, static _ => -1f);
        var wasDown = actors.ToDictionary(static pair => pair.Key, static pair => pair.Value.OnGround);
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
                    Require(actor.LastStartedClip == ContactAnimationPlan.GetUp || !actor.HasRig,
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

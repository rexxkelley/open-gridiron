// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Between-play transition checks, run by <c>--exhibition-check</c>: the umpire relays the dead ball to the spot on
/// his own clock, players keep personal space on the walk in and the break, a late call hurries the unit through the
/// huddle and eases it onto the line, and a human's caller opens before the huddle forms.
/// </summary>
internal static class PreSnapTransitionChecks
{
    private const float Frame = 1f / 60f;
    private static readonly float BallRadius = FootballProperties.Reference.RadiusMeters;

    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        float heldSeconds = CheckRelayFromCarrier();
        float looseSeconds = CheckRelayLooseBall();
        float appearSeconds = CheckRelayAppearAtSpot();
        float crowdGap = CheckCrowdSpacing();
        float rampRatio = CheckHurriedBreak();
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_PRESNAP_PLANNER_OK relay_held_s={heldSeconds:F2} relay_loose_s={looseSeconds:F2} " +
            $"relay_appear_set_s={appearSeconds:F2} " +
            $"crowd_min_gap_m={crowdGap:F2} break_end_speed_ratio={rampRatio:F2}"));
        CheckHumanCallerFlow(host);
        CheckHumanOffenseFastForward(host);
        CheckHeldPreSnapStances(host);
    }

    /// <summary>
    /// A formation bound at the line without a break (presentation switched on at the snap spot, as the graphics
    /// review does): with the snap held, every player in a stance state must play it. Nothing but the pre-snap
    /// settle drives locomotion here, so without it every skill player stood on Idle.
    /// </summary>
    private static void CheckHeldPreSnapStances(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(catalog.Teams[0].Id, catalog.Teams[1].Id, ControlMode.Human, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 42, QuarterLengthSeconds: 900, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        controller.SetProcess(false);
        try
        {
            PlayCallerChecks.AdvanceToFirstScrimmagePlaySelection(controller, CoinTossChoice.Receive);
            TeamSide attack = controller.Match.Snapshot.Possession;
            TeamSide defend = attack == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            Require(controller.TrySubmitGameCommand(attack, ExhibitionCommandKind.SelectOffensePlay, playId: "shotgun-outside-zone"),
                "The offense call must be admitted.");
            controller.AdvanceOneAuthoritativeTick();
            controller.PresentActivePlay(Frame);
            Require(controller.TrySubmitGameCommand(defend, ExhibitionCommandKind.SelectDefensePlay, playId: "base-43-cover2"),
                "The defense call must be admitted.");
            for (int i = 0; i < 600 && controller.Match.Snapshot.Phase != ExhibitionPhase.PreSnap; i++)
            {
                controller.AdvanceOneAuthoritativeTick();
                controller.PresentActivePlay(Frame);
            }

            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap, "The fixture must reach the line.");
            for (int frame = 0; frame < 30; frame++)
            {
                controller.PresentActivePlay(Frame);
            }

            List<ContactActor> staged = [.. controller.ActivePlayActorsForCheck.Values.Where(static a => a.StateClip is not null)];
            List<string> idle = [.. staged.Where(static a => a.PlayingClip != a.StateClip)
                .Select(static a => $"{a.RoleLabel}:{a.StateClip}/{a.PlayingClip}")];
            Require(staged.Count >= 18 && idle.Count == 0,
                $"A held pre-snap must show every stance ({staged.Count} staged, not playing: {string.Join(' ', idle)}).");
            GD.Print(string.Create(CultureInfo.InvariantCulture, $"OPENGRIDIRON_PRESNAP_STANCES_OK staged={staged.Count}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// A carrier walks off toward his huddle; the umpire comes in, takes a short toss once the carrier is up, carries
    /// the ball to the spot and sets it down. The ball never jumps, rides in his hands while he carries it and ends
    /// exactly on the spot; the umpire accelerates and stops smoothly.
    /// </summary>
    private static float CheckRelayFromCarrier()
    {
        var spot = new Vector3(6f, 0f, 1.5f);
        var hand = new Vector3(0f, 1.05f, 0f);
        var official = new Vector3(-1f, 0f, 9f);
        var relay = new BallSpotRelay(hand, spot, held: true, delaySeconds: 0.55f, BallRadius);
        var stages = new List<BallSpotRelay.RelayStage>();
        Vector3 lastBall = hand;
        float lastSpeed = 0f;
        float t = 0f;
        float tossDistance = -1f;
        for (int frame = 0; frame < 900 && !relay.Done; frame++, t += Frame)
        {
            // The carrier is down for the first 0.8 s, then walks back toward his huddle.
            if (t > 0.8f)
            {
                hand += new Vector3(-1.4f * Frame, 0f, 0f);
            }

            relay.Advance(Frame, hand, ballResting: t > 0.8f, official, 0f);
            if (relay.ControlsOfficial)
            {
                official = relay.OfficialPosition;
            }

            if (stages.Count == 0 || stages[^1] != relay.Stage)
            {
                if (relay.Stage == BallSpotRelay.RelayStage.Toss)
                {
                    tossDistance = new Vector2(hand.X - official.X, hand.Z - official.Z).Length();
                    Require(t > 0.8f, "The carrier must be on his feet before he tosses the ball.");
                }

                stages.Add(relay.Stage);
            }

            Vector3 ball = relay.OwnsBall ? relay.BallPosition : hand;
            Require(ball.DistanceTo(lastBall) <= 0.2f, $"The relayed ball must not jump ({ball.DistanceTo(lastBall):F2} m at {t:F2}s).");
            lastBall = ball;
            if (relay.Stage == BallSpotRelay.RelayStage.Carry)
            {
                Require(relay.BallPosition.DistanceTo(relay.CarryPoint()) < 0.01f,
                    "The umpire must carry the ball in his hands to the spot.");
            }

            float speed = relay.OfficialSpeed;
            Require(speed <= BallSpotRelay.ApproachSpeed + 0.01f && MathF.Abs(speed - lastSpeed) <=
                BallSpotRelay.Acceleration * Frame + 0.02f, $"The umpire must not pop in speed ({lastSpeed:F2} -> {speed:F2}).");
            lastSpeed = speed;
        }

        Require(relay.Done && stages.SequenceEqual(new[]
            {
                BallSpotRelay.RelayStage.Waiting, BallSpotRelay.RelayStage.Approach, BallSpotRelay.RelayStage.Toss,
                BallSpotRelay.RelayStage.Carry, BallSpotRelay.RelayStage.Place, BallSpotRelay.RelayStage.Done
            }), $"The relay must run approach, toss, carry, place ({string.Join(",", stages)}).");
        Require(tossDistance is > 0f and <= BallSpotRelay.TossRangeMeters + 0.3f,
            $"The toss must be a short one from close range ({tossDistance:F2} m).");
        Require(relay.BallPosition.DistanceTo(new Vector3(spot.X, BallRadius, spot.Z)) < 0.001f,
            "The ball must rest exactly on the spot.");
        float stand = new Vector2(official.X - spot.X, official.Z - spot.Z).Length();
        Require(MathF.Abs(stand - BallSpotRelay.SetBackMeters) < 0.12f,
            $"The umpire must set the ball down just in front of him ({stand:F2} m from the spot).");
        return t;
    }

    /// <summary>An incomplete pass: the umpire waits for the bouncing ball to settle, picks it up and spots it.</summary>
    private static float CheckRelayLooseBall()
    {
        var spot = new Vector3(0f, 0f, 0f);
        var ball = new Vector3(-6f, 0.4f, 7f);
        var official = new Vector3(-2f, 0f, 9f);
        var relay = new BallSpotRelay(ball, spot, held: false, delaySeconds: 0.3f, BallRadius);
        float t = 0f;
        bool pickedUp = false;
        for (int frame = 0; frame < 900 && !relay.Done; frame++, t += Frame)
        {
            bool resting = t > 1.0f;
            if (!resting)
            {
                ball += new Vector3(1.5f * Frame, 0f, 0f);
            }
            else
            {
                ball.Y = BallRadius;
            }

            relay.Advance(Frame, ball, resting, official, 0f);
            if (relay.ControlsOfficial)
            {
                official = relay.OfficialPosition;
            }

            if (!resting)
            {
                Require(!relay.OwnsBall, "The umpire must not take a ball that is still bouncing.");
            }

            if (relay.Stage == BallSpotRelay.RelayStage.PickUp && !pickedUp)
            {
                pickedUp = true;
                Require(new Vector2(official.X - ball.X, official.Z - ball.Z).Length() < 0.7f,
                    "The umpire must reach the ball before he picks it up.");
            }
        }

        Require(pickedUp && relay.Done && relay.BallPosition.DistanceTo(new Vector3(0f, BallRadius, 0f)) < 0.001f,
            "A loose ball must be picked up and spotted.");
        return t;
    }

    /// <summary>
    /// The play-call screen opens while the carrier still has the ball (or the umpire is still jogging in): nobody
    /// waits. The umpire appears a step from the spot, on the side he stood, with the ball in his hands, and sets it
    /// down within <see cref="BallSpotRelay.PlaceSeconds"/>; after the appear frame the ball moves smoothly onto the spot.
    /// </summary>
    private static float CheckRelayAppearAtSpot()
    {
        float worst = 0f;
        foreach ((Vector3 official, BallSpotRelay.RelayStage advanceTo) in new[]
        {
            (new Vector3(0f, 0f, 6f), BallSpotRelay.RelayStage.Waiting),
            (new Vector3(0f, 0f, 30f), BallSpotRelay.RelayStage.Approach)
        })
        {
            var hand = new Vector3(0f, 1.05f, 0f);
            var spot = new Vector3(4f, 0f, 0f);
            var relay = new BallSpotRelay(hand, spot, held: true, delaySeconds: 0.2f, BallRadius);
            Vector3 umpire = official;
            for (int frame = 0; frame < 120 && relay.Stage != advanceTo; frame++)
            {
                relay.Advance(Frame, hand, ballResting: true, umpire, 0f);
                umpire = relay.ControlsOfficial ? relay.OfficialPosition : umpire;
            }

            Require(relay.Stage == advanceTo, $"The fixture must reach {advanceTo} ({relay.Stage}).");
            relay.AppearAtSpot(umpire);
            Require(relay is { Appeared: true, Stage: BallSpotRelay.RelayStage.Place, OwnsBall: true, Held: false },
                $"Opening the caller must put the ball in the umpire's hands at the spot ({relay.Stage}).");
            var flatSpot = new Vector2(spot.X, spot.Z);
            var flatUmpire = new Vector2(relay.OfficialPosition.X, relay.OfficialPosition.Z);
            Require(MathF.Abs(flatUmpire.DistanceTo(flatSpot) - BallSpotRelay.SetBackMeters) < 0.01f,
                $"The umpire must appear a step from the spot ({flatUmpire.DistanceTo(flatSpot):F2} m).");
            Require(MathF.Sign(relay.OfficialPosition.Z - spot.Z) == MathF.Sign(umpire.Z - spot.Z),
                "The umpire must appear on the side he was standing.");
            Require(relay.BallPosition.DistanceTo(relay.CarryPoint()) < 0.001f, "The ball must appear in his hands.");

            Vector3 lastBall = relay.BallPosition;
            float t = 0f;
            for (int frame = 0; frame < 120 && !relay.Done; frame++, t += Frame)
            {
                relay.Advance(Frame, hand, ballResting: true, relay.OfficialPosition, relay.OfficialYaw);
                Require(relay.BallPosition.DistanceTo(lastBall) <= 0.2f,
                    $"The appeared ball must not jump while it is set ({relay.BallPosition.DistanceTo(lastBall):F2} m).");
                lastBall = relay.BallPosition;
            }

            Require(relay.Done && relay.BallPosition.DistanceTo(new Vector3(spot.X, BallRadius, spot.Z)) < 0.001f &&
                t <= BallSpotRelay.PlaceSeconds + 2f * Frame, $"The appeared ball must be set at the spot at once ({t:F2}s).");
            worst = MathF.Max(worst, t);

            relay.AppearAtSpot(umpire);
            Require(relay.Done, "A ball already set must stay set.");
        }

        return worst;
    }

    /// <summary>
    /// Two players swapping sides head-on and four more crossing in an X: the planned straight lines pass through
    /// each other; the spacing layer keeps bodies apart without a jump and still lands everyone exactly on his mark.
    /// </summary>
    private static float CheckCrowdSpacing()
    {
        FieldPoint[] from =
        [
            new(-4f, 0f, 0f), new(4f, 0f, 0f), new(-3f, -3f, 0f), new(3f, 3f, 0f), new(-3f, 3f, 0f), new(3f, -3f, 0f)
        ];
        FieldPoint[] to =
        [
            new(4f, 0.05f, 0f), new(-4f, -0.05f, 0f), new(3f, 3f, 0f), new(-3f, -3f, 0f), new(3f, -3f, 0f), new(-3f, 3f, 0f)
        ];
        MatchSnapshot start = Poses(from);
        MatchSnapshot end = Poses(to);
        var transition = new ExhibitionHuddleTransition(start, end, 2.0f, Transform3D.Identity, breaking: true);
        var crowd = new CrowdSpacing(from.Length, end);
        float plannedGap = float.MaxValue;
        float gap = float.MaxValue;
        MatchSnapshot last = start;
        for (int frame = 0; frame < 400 && !transition.Complete; frame++)
        {
            transition.Advance(Frame);
            MatchSnapshot planned = transition.Sample();
            MatchSnapshot shown = crowd.Apply(planned, Frame, arrival: transition.PlayerProgress);
            plannedGap = MathF.Min(plannedGap, MinGap(planned));
            gap = MathF.Min(gap, MinGap(shown));
            for (int i = 0; i < from.Length; i++)
            {
                float step = FieldPoint.Distance(shown.Players[i].PositionMeters, last.Players[i].PositionMeters);
                Require(step < 0.25f, $"Spacing must not make P{i + 1} jump ({step:F2} m).");
            }

            last = shown;
        }

        Require(plannedGap < 0.3f, $"The fixture must make planned paths collide ({plannedGap:F2} m).");
        Require(gap >= 2f * CrowdSpacing.RadiusMeters - 0.06f,
            $"Players must not walk through each other (closest {gap:F2} m).");
        for (int i = 0; i < from.Length; i++)
        {
            Require(FieldPoint.Distance(last.Players[i].PositionMeters, to[i]) < 0.001f,
                $"P{i + 1} must still land exactly on his mark.");
        }

        return gap;
    }

    /// <summary>
    /// A call before the huddle formed: the unit hurries into the huddle (carrying its walking speed in), breaks it
    /// together, and jogs to the line with a steady run that eases off over the last stretch.
    /// </summary>
    private static float CheckHurriedBreak()
    {
        int n = 11;
        var from = new FieldPoint[n];
        var huddle = new FieldPoint[n];
        var line = new FieldPoint[n];
        var walking = new FieldPoint[n];
        for (int i = 0; i < n; i++)
        {
            float angle = i * MathF.Tau / n;
            // Mid-gather: most are a few metres out; the last is a receiver still 25 m downfield.
            from[i] = i == n - 1 ? new FieldPoint(18f, 9f, 0f)
                : new FieldPoint(-4f + 3f * MathF.Cos(angle), 3f * MathF.Sin(angle), 0f);
            walking[i] = new FieldPoint(-1.3f, 0f, 0f);
            huddle[i] = new FieldPoint(-7f + 1.8f * MathF.Cos(angle), 1.8f * MathF.Sin(angle), 0f);
            line[i] = new FieldPoint(-0.5f - (i % 3) * 2f, -10f + 2f * i, 0f);
        }

        MatchSnapshot start = Poses(from, walking);
        var transition = new ExhibitionHuddleTransition(start, Poses(line), 1.2f, Transform3D.Identity, breaking: true,
            carryStartVelocity: true, via: Poses(huddle));
        Require(transition.HasLead && transition.InLead, "A late call must lead with a hurried huddle.");
        float leadPeak = 0f;
        for (float t = 0f; t < transition.LeadSeconds; t += Frame)
        {
            leadPeak = MathF.Max(leadPeak, transition.SampleAt(t).Players.Max(static p => p.VelocityMetersPerSecond.Length()));
        }

        Require(leadPeak is > 5.5f and <= 9.6f,
            $"The walk-in must hurry at a run, within a sprint (peak {leadPeak:F1} m/s, lead {transition.LeadSeconds:F2}s).");
        MatchSnapshot first = transition.SampleAt(Frame);
        for (int i = 0; i < n; i++)
        {
            Require(FieldPoint.Distance(first.Players[i].VelocityMetersPerSecond, walking[i]) < 0.35f,
                "The hurried walk-in must carry the players' walking speed, not restart from rest.");
        }

        Require(transition.GoesStraightToSpot(n - 1) && Enumerable.Range(0, n - 1).All(i => !transition.GoesStraightToSpot(i)),
            "Only the player who cannot make the huddle in time may run straight to his spot.");
        Require(transition.LeadSeconds <= ExhibitionHuddleTransition.MaxLeadSeconds + ExhibitionHuddleTransition.HuddleBeatSeconds + 0.01f,
            $"The hurried huddle must not wait for the far receiver ({transition.LeadSeconds:F2}s).");
        MatchSnapshot inHuddle = transition.SampleAt(transition.LeadSeconds - 0.01f);
        for (int i = 0; i < n - 1; i++)
        {
            Require(FieldPoint.Distance(inHuddle.Players[i].PositionMeters, huddle[i]) < 0.01f,
                "Everyone near enough must be in the huddle before it breaks.");
        }

        float worstRatio = 0f;
        float breakSeconds = transition.DurationSeconds - transition.LeadSeconds;
        for (int i = 0; i < n - 1; i++)
        {
            float peak = 0f;
            for (float t = transition.LeadSeconds; t <= transition.DurationSeconds; t += Frame)
            {
                peak = MathF.Max(peak, transition.SampleAt(t).Players[i].VelocityMetersPerSecond.Length());
            }

            float nearEnd = transition.SampleAt(transition.DurationSeconds - 0.08f * breakSeconds).Players[i]
                .VelocityMetersPerSecond.Length();
            worstRatio = MathF.Max(worstRatio, nearEnd / MathF.Max(peak, 0.01f));
            Require(peak <= 9.6f, $"The break must stay within a sprint ({peak:F1} m/s).");
        }

        MatchSnapshot set = transition.SampleAt(transition.DurationSeconds);
        Require(set.Players.Select(static p => p.PositionMeters).Zip(line)
                .All(static pair => FieldPoint.Distance(pair.First, pair.Second) < 0.001f),
            "The break must end exactly on the formation.");
        Require(worstRatio < 0.35f, $"Players must ramp down just before their marks (end/peak {worstRatio:F2}).");
        return worstRatio;
    }

    /// <summary>
    /// A human (defense) plays an AI offense with presentation on: after a scrimmage whistle the caller opens before
    /// the unit has formed its huddle, the call hurries everyone in and out to the line, the umpire relays the ball
    /// to the spot independently of the players, no two players pass through each other, and nobody jumps.
    /// </summary>
    private static void CheckHumanCallerFlow(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Ai, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 2031, QuarterLengthSeconds: 300, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        controller.SetProcess(false);
        try
        {
            AdvanceToScrimmageSelection(controller);
            controller.EnablePresentationForCheck();
            SelectDefense(controller);

            // Run the play to its whistle.
            bool whistled = false;
            for (int frame = 0; frame < 6000 && !whistled; frame++)
            {
                controller._Process(Frame);
                whistled = controller.Match.Snapshot.Phase == ExhibitionPhase.DeadBall && controller.AfterPlayForCheck is not null;
            }

            Require(whistled, "The AI offense's play must reach the whistle.");
            float sinceWhistle = 0f;
            float callerAt = -1f;
            float huddleFormedAt = -1f;
            float relayDoneAt = -1f;
            bool sawLead = false;
            bool sawAppear = false;
            bool appearedLastFrame = false;
            int breakStartClock = -1;
            int breakEndClock = -1;
            float breakRealSeconds = 0f;
            bool breakUnfinishedAtSnap = false;
            float maxRoot = 0f;
            float maxBall = 0f;
            float minGap = float.MaxValue;
            string gapAt = "";
            string ballAt = "";
            string rootAt = "";
            Dictionary<PlayerId, Vector3>? roots = null;
            IReadOnlyDictionary<PlayerId, ContactActor>? actors = null;
            var downed = new HashSet<PlayerId>();
            Vector3? lastBall = null;
            bool lastHeld = false;
            BallSpotRelay? relayed = null;
            for (int frame = 0; frame < 3000; frame++)
            {
                ExhibitionSnapshot before = controller.Match.Snapshot;
                if (before.Phase == ExhibitionPhase.PlaySelection && callerAt < 0f)
                {
                    controller.PlayCaller.SettleFadesForCheck();
                    if (controller.PlayCaller.IsPlayCallerVisible)
                    {
                        callerAt = sinceWhistle;
                        // Call as soon as the caller opens: the unit has not reached its huddle yet.
                        SelectDefense(controller);
                    }
                }

                controller._Process(Frame);
                sinceWhistle += Frame;
                ExhibitionSnapshot snap = controller.Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.LivePlay)
                {
                    breakUnfinishedAtSnap = breakEndClock < 0;
                    break;
                }

                ExhibitionHuddleTransition? huddle = controller.HuddleForCheck;
                if (huddle is { Breaking: true, Complete: false } && snap.Phase == ExhibitionPhase.PreSnap)
                {
                    breakStartClock = breakStartClock < 0 ? before.PlayClock.RemainingTicks : breakStartClock;
                    breakRealSeconds += Frame;
                }
                else if (breakStartClock >= 0 && breakEndClock < 0)
                {
                    breakEndClock = snap.PlayClock.RemainingTicks;
                }

                sawLead |= huddle is { HasLead: true };
                if (huddleFormedAt < 0f && (huddle is { Breaking: false, Complete: true } || huddle is { HasLead: true, InLead: false }))
                {
                    huddleFormedAt = sinceWhistle;
                }

                bool appearFrame = false;
                if (controller.BallRelayForCheck is { } relay)
                {
                    relayed = relay;
                    appearFrame = relay.Appeared && !appearedLastFrame;
                    appearedLastFrame = relay.Appeared;
                    if (appearFrame)
                    {
                        sawAppear = true;
                        Require(snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap,
                            $"The umpire must appear with the ball once the call is up, not in {snap.Phase}.");
                    }

                    if (relay.Stage is BallSpotRelay.RelayStage.Carry or BallSpotRelay.RelayStage.Place && !relay.Done)
                    {
                        Vector3 umpire = controller.OfficialsForCheck.OfficialPosition(controller.BallRelayOfficialForCheck);
                        Require(new Vector2(relay.BallPosition.X - umpire.X, relay.BallPosition.Z - umpire.Z).Length() < 0.6f,
                            "While the ball is carried or set it must be in the relay official's hands.");
                    }

                    if (relay.Done && relayDoneAt < 0f)
                    {
                        relayDoneAt = sinceWhistle;
                    }
                }

                if (controller.HuddlePoseForCheck is { } pose && huddle is not null)
                {
                    float gapNow = MinGap(pose, huddle.Target, huddle.Via);
                    if (gapNow < minGap)
                    {
                        minGap = gapNow;
                        (int a, int b) = ClosestPair(pose, huddle.Target, huddle.Via);
                        gapAt = string.Create(CultureInfo.InvariantCulture,
                            $"{(huddle.Breaking ? huddle.InLead ? "lead" : "break" : "gather")} t={huddle.ElapsedSeconds:F2}/{huddle.DurationSeconds:F2} " +
                            $"pair={a}/{b} progress={huddle.PlayerProgress(a):F2}/{huddle.PlayerProgress(b):F2} " +
                            $"direct={huddle.GoesStraightToSpot(a)}/{huddle.GoesStraightToSpot(b)} " +
                            $"marks={FieldPoint.Distance(huddle.Target.Players[a].PositionMeters, huddle.Target.Players[b].PositionMeters):F2} " +
                            $"lead={huddle.LeadSeconds:F2}");
                    }
                }

                IReadOnlyDictionary<PlayerId, ContactActor> current = controller.ActivePlayActorsForCheck;
                bool rebuilt = actors is not null && !ReferenceEquals(actors, current);
                foreach ((PlayerId id, ContactActor actor) in current)
                {
                    Vector3 at = actor.Root.GlobalPosition with { Y = 0 };
                    // Tackle bodies (on the turf, in a physics tackle, re-rooting through the get-up) belong to the
                    // after-play checks; this measures the upright walk-off, huddle and break.
                    bool tackleBody = actor.OnGround || actor.InPhysicsTackle || downed.Contains(id) ||
                        ContactAnimationPlan.IsGetUp(actor.LastStartedClip);
                    if (tackleBody)
                    {
                        downed.Add(id);
                    }

                    if (!ContactAnimationPlan.IsGetUp(actor.LastStartedClip) && !actor.OnGround && !actor.InPhysicsTackle)
                    {
                        downed.Remove(id);
                    }

                    // A fast-forwarded break moves everyone proportionally faster; measure it on its own timeline.
                    float rate = huddle is { Breaking: true } ? controller.BreakPlaybackRate(huddle) : 1f;
                    if (roots is not null && !rebuilt && !tackleBody && roots.TryGetValue(id, out Vector3 was) &&
                        was.DistanceTo(at) / rate > maxRoot)
                    {
                        maxRoot = was.DistanceTo(at) / rate;
                        rootAt = $"P{id.Value} {snap.Phase} t={sinceWhistle:F2}";
                    }
                }

                actors = current;
                roots = current.ToDictionary(static pair => pair.Key, static pair => pair.Value.Root.GlobalPosition with { Y = 0 });
                if (controller.PlayBallVisibleForCheck && controller.BallVisualPositionForCheck is { } ball)
                {
                    bool held = controller.PlayBallHeldForCheck;
                    // The appear frame is the one deliberate cut: the ball goes from wherever it was to the umpire.
                    if (lastBall is { } previousBall && !(held && lastHeld) && !appearFrame && previousBall.DistanceTo(ball) > maxBall)
                    {
                        maxBall = previousBall.DistanceTo(ball);
                        ballAt = string.Create(CultureInfo.InvariantCulture,
                            $"{snap.Phase} t={sinceWhistle:F2} held={lastHeld}->{held} relay={controller.BallRelayForCheck?.Stage} " +
                            $"break={controller.IsHuddleBreakForCheck} from={previousBall} to={ball}");
                    }

                    lastBall = ball;
                    lastHeld = held;
                }
            }

            Require(callerAt > 0f, "The caller must open after the whistle.");
            Require(huddleFormedAt < 0f || callerAt < huddleFormedAt,
                $"The caller must open before the huddle forms (caller {callerAt:F2}s, huddle {huddleFormedAt:F2}s).");
            Require(sawLead, "A call before the huddle formed must hurry the unit through it.");
            Require(sawAppear && relayed is { Done: true } && relayDoneAt > 0f && relayDoneAt <= callerAt + 0.6f,
                $"The umpire must appear with the ball when the call is up and set it at once (caller {callerAt:F2}s, " +
                $"set {relayDoneAt:F2}s).");
            Require(breakStartClock > 0 && breakEndClock >= 0, "The fixture must see the whole break.");
            Require(!breakUnfinishedAtSnap, "The AI offense must not snap before its unit is set.");
            int drained = breakStartClock - breakEndClock;
            Require(drained > 0, $"The play clock must keep running through the break ({drained} ticks).");
            // Personal space is 0.84 m; a runner squeezing past players already set on their marks may brush
            // shoulders, but torsos (about 0.5 m across) never pass through each other.
            Require(minGap >= 0.5f,
                $"Players must not pass through each other between plays (closest {minGap:F2} m, {gapAt}).");
            Require(maxRoot <= 0.35f, $"No actor may jump between plays ({maxRoot:F2} m at {rootAt}).");
            Require(maxBall <= 0.5f, $"The drawn ball must not jump between plays ({maxBall:F2} m, {ballAt}).");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_PRESNAP_FLOW_OK caller_s={callerAt:F2} huddle_s={huddleFormedAt:F2} relay_done_s={relayDoneAt:F2} " +
                $"break_real_s={breakRealSeconds:F2} break_clock_s={drained / (float)ExhibitionMatch.TickRateHz:F2} " +
                $"min_gap_m={minGap:F2} max_root_step_m={maxRoot:F3} max_ball_step_m={maxBall:F3}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static void AdvanceToScrimmageSelection(ExhibitionController controller, TeamSide offense = TeamSide.Home)
    {
        for (int tick = 0; tick < 20_000; tick++)
        {
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff &&
                !snap.DownDistance.IsTryAttempt && snap.DownDistance.Down < 4 && snap.Possession == offense)
            {
                return;
            }

            Require(snap.Phase != ExhibitionPhase.Final, $"The fixture never reached a {offense} scrimmage call.");
            switch (snap.Phase)
            {
                case ExhibitionPhase.CoinToss:
                    controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                        tossCall: CoinTossCall.Heads,
                        tossChoice: offense == TeamSide.Away ? CoinTossChoice.Receive : CoinTossChoice.Kick);
                    break;
                case ExhibitionPhase.PenaltyEnforcement when !snap.PendingPenalties.IsDefaultOrEmpty:
                    controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.AcceptPenalty);
                    break;
                case ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap when snap.DownDistance.IsKickoff:
                    controller.TrySubmitGameCommand(snap.KickingTeam ?? snap.Possession, ExhibitionCommandKind.KickIntent,
                        kick: ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.94f, 0f, 0f));
                    break;
                case ExhibitionPhase.PlaySelection when snap.SelectedDefensePlayId is null &&
                    snap.Possession != TeamSide.Away:
                    controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectDefensePlay, playId: "cover2");
                    break;
                case ExhibitionPhase.PlaySelection when snap.Possession == TeamSide.Away && snap.SelectedOffensePlayId is null:
                    controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectOffensePlay,
                        playId: "shotgun-inside-zone");
                    break;
                case ExhibitionPhase.PreSnap when snap.Possession == TeamSide.Away:
                    controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.Snap);
                    break;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException($"The fixture never reached a {offense} scrimmage call.");
    }

    /// <summary>
    /// A human offense (presentation on) calls its next play right after a whistle: the break fast-forwards to the
    /// line on screen and the play clock runs faster than real time through it, stopping at the floor so the human
    /// still has real time to snap; the authority never snaps for him.
    /// </summary>
    private static void CheckHumanOffenseFastForward(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Ai, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 2032, QuarterLengthSeconds: 300, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        controller.SetProcess(false);
        try
        {
            AdvanceToScrimmageSelection(controller, TeamSide.Away);
            controller.EnablePresentationForCheck();
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-inside-zone"), "The human offense call must be admitted.");
            bool snapped = false;
            bool whistled = false;
            for (int frame = 0; frame < 9000 && !whistled; frame++)
            {
                ExhibitionSnapshot now = controller.Match.Snapshot;
                if (now.Phase == ExhibitionPhase.PreSnap && !snapped && !controller.IsHuddleBreakForCheck)
                {
                    snapped = controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.Snap);
                }

                controller._Process(Frame);
                whistled = snapped && controller.Match.Snapshot.Phase == ExhibitionPhase.DeadBall &&
                    controller.AfterPlayForCheck is not null;
            }

            Require(whistled, "The human offense's first play must reach the whistle.");
            bool called = false;
            int breakStartClock = -1;
            int breakEndClock = -1;
            float breakRealSeconds = 0f;
            float maxRate = 0f;
            for (int frame = 0; frame < 3000 && breakEndClock < 0; frame++)
            {
                ExhibitionSnapshot before = controller.Match.Snapshot;
                Require(before.Phase is not (ExhibitionPhase.LivePlay or ExhibitionPhase.Final),
                    $"Nothing may snap for the human offense ({before.Phase}).");
                if (!called && before.Phase == ExhibitionPhase.PlaySelection && before.SelectedOffensePlayId is null)
                {
                    controller.PlayCaller.SettleFadesForCheck();
                    if (controller.PlayCaller.IsPlayCallerVisible)
                    {
                        called = controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectOffensePlay,
                            playId: "shotgun-inside-zone");
                    }
                }

                controller._Process(Frame);
                ExhibitionSnapshot after = controller.Match.Snapshot;
                if (controller.HuddleForCheck is { Breaking: true, Complete: false } huddle &&
                    after.Phase == ExhibitionPhase.PreSnap)
                {
                    breakStartClock = breakStartClock < 0 ? before.PlayClock.RemainingTicks : breakStartClock;
                    breakRealSeconds += Frame;
                    maxRate = MathF.Max(maxRate, controller.BreakPlaybackRate(huddle));
                }
                else if (breakStartClock >= 0)
                {
                    breakEndClock = after.PlayClock.RemainingTicks;
                }
            }

            Require(called && breakStartClock > 0 && breakEndClock >= 0,
                $"The fixture must call a play and see its break (called={called}, start={breakStartClock}).");
            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap, "The human still owns the snap.");
            int drained = breakStartClock - breakEndClock;
            float realTicks = breakRealSeconds * ExhibitionMatch.TickRateHz;
            Require(maxRate >= ExhibitionController.MinBreakPlaybackRate - 0.001f,
                $"A human's break must play back fast-forwarded (rate {maxRate:F2}).");
            Require(breakRealSeconds <= ExhibitionController.TargetBreakRealSeconds + 1.5f,
                $"The fast-forwarded break must not keep the human waiting ({breakRealSeconds:F2}s).");
            Require(drained >= 3f * realTicks || breakEndClock <= ExhibitionController.FastForwardPlayClockFloorTicks + 1,
                $"The play clock must run fast through the break ({drained} ticks in {realTicks:F0} real ticks).");
            Require(breakEndClock >= ExhibitionController.FastForwardPlayClockFloorTicks - 1,
                $"The fast-forward must leave the human real time to snap ({breakEndClock} ticks left).");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_PRESNAP_FASTFORWARD_OK break_real_s={breakRealSeconds:F2} playback_x={maxRate:F2} " +
                $"clock_drained_s={drained / (float)ExhibitionMatch.TickRateHz:F2} " +
                $"play_clock_left_s={breakEndClock / (float)ExhibitionMatch.TickRateHz:F2}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static void SelectDefense(ExhibitionController controller)
    {
        ExhibitionSnapshot snap = controller.Match.Snapshot;
        if (snap.Phase == ExhibitionPhase.PlaySelection && snap.SelectedDefensePlayId is null)
        {
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectDefensePlay, playId: "cover2"),
                "The human defense call must be admitted.");
        }
    }

    private static MatchSnapshot Poses(FieldPoint[] at, FieldPoint[]? velocity = null)
    {
        var players = new PlayerSnapshot[at.Length];
        for (int i = 0; i < at.Length; i++)
        {
            players[i] = new PlayerSnapshot(new EntityId(i + 1), new PlayerId(i + 1), new TeamId(1), at[i],
                velocity?[i] ?? default, 0);
        }

        return new MatchSnapshot(new MatchId(1), new SimulationTick(1), players);
    }

    /// <summary>The closest two players come, ignoring pairs whose own marks are closer than personal space.</summary>
    private static float MinGap(MatchSnapshot poses, params MatchSnapshot?[] marks)
    {
        float gap = float.MaxValue;
        for (int i = 0; i < poses.Players.Count; i++)
        {
            for (int j = i + 1; j < poses.Players.Count; j++)
            {
                if (marks.Any(mark => mark is not null && mark.Players.Count == poses.Players.Count &&
                    FieldPoint.Distance(mark.Players[i].PositionMeters, mark.Players[j].PositionMeters) <
                    2f * CrowdSpacing.RadiusMeters + 0.05f))
                {
                    continue;
                }

                FieldPoint a = poses.Players[i].PositionMeters;
                FieldPoint b = poses.Players[j].PositionMeters;
                gap = MathF.Min(gap, new System.Numerics.Vector2(a.X - b.X, a.Y - b.Y).Length());
            }
        }

        return gap;
    }

    private static (int, int) ClosestPair(MatchSnapshot poses, params MatchSnapshot?[] marks)
    {
        float gap = float.MaxValue;
        (int, int) pair = (-1, -1);
        for (int i = 0; i < poses.Players.Count; i++)
        {
            for (int j = i + 1; j < poses.Players.Count; j++)
            {
                if (marks.Any(mark => mark is not null && mark.Players.Count == poses.Players.Count &&
                    FieldPoint.Distance(mark.Players[i].PositionMeters, mark.Players[j].PositionMeters) <
                    2f * CrowdSpacing.RadiusMeters + 0.05f))
                {
                    continue;
                }

                FieldPoint a = poses.Players[i].PositionMeters;
                FieldPoint b = poses.Players[j].PositionMeters;
                float d = new System.Numerics.Vector2(a.X - b.X, a.Y - b.Y).Length();
                if (d < gap)
                {
                    gap = d;
                    pair = (i, j);
                }
            }
        }

        return pair;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

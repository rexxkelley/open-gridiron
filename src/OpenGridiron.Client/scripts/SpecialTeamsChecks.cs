// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using System.Globalization;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless special-teams presentation checks. On the rigged athlete the kicking foot meets the committed ball at the
/// strike tick with the plant foot beside it and the torso upright, in both kicking directions and for each kick kind,
/// and the holder's hand is on the point-down ball. Through the production controller the waiting unit stands on the
/// authority's alignment, walks (never snaps) to a changed call, and hands off to the live kick without a pop. Runs
/// from <c>--special-teams-check</c> and the exhibition check.
/// </summary>
internal static class SpecialTeamsChecks
{
    private const float StepSeconds = 1f / 60f;

    /// <summary>The live window is 34 ticks; the strike is tick 15.</summary>
    private const int WindowTicks = 34;

    private const int ContactTick = 15;

    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var scene = new Node3D { Name = "KickPoseCheck" };
        host.AddChild(scene);
        try
        {
            // The live field goal unit at the strike (LiveKickPlay.PlaceKick): the kicker's root 0.45 m behind and
            // 0.40 m left of the spot, still on the line of his two-step approach.
            double approach = Math.Atan2(-1.35, 2.15);
            float held = 0.14f * MathF.Cos(ExhibitionKickPresentation.HoldTiltRadians);
            CheckStrike(scene, "field-goal+x", new FieldPoint(-0.45f, 0.40f, 0), approach, new FieldPoint(0, 0, held), 1,
                placeBody: true, speed: 4.2f);
            CheckStrike(scene, "field-goal-x", new FieldPoint(0.45f, -0.40f, 0), approach + MathF.PI,
                new FieldPoint(0, 0, held), -1, placeBody: true, speed: 4.2f);
            // The kickoff kicker runs straight through the tee spot.
            CheckStrike(scene, "kickoff", new FieldPoint(0, 0, 0), 0, new FieldPoint(0, 0, 0.24f), 1,
                placeBody: true, speed: 4.5f);
            // The punter stands on his mark and drops the ball onto his foot in front of him.
            CheckStrike(scene, "punt-x", new FieldPoint(0, 0, 0), -Math.PI,
                new FieldPoint(-ExhibitionKickPresentation.PuntStrikeAheadMeters, 0,
                    ExhibitionKickPresentation.PuntStrikeHeightMeters), -1, placeBody: false, speed: 0);
            CheckAuthoredKicks(scene);
            CheckHolder(scene, 1);
            CheckHolder(scene, -1);
        }
        finally
        {
            host.RemoveChild(scene);
            scene.QueueFree();
        }

        CheckAlignmentHandoff(host);
        CheckOnsideMidGlideHandoff(host);
        CheckScoredKickFollowThrough(host);
        CheckPuntBallTracksAuthority(host);
    }

    /// <summary>
    /// The kickoff unit waits on the authority's alignment, walks to a changed call at bounded speed, and the live
    /// kick's actors take over from exactly where the waiting unit stood, easing out the stance jitter.
    /// </summary>
    private static void CheckAlignmentHandoff(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Human, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 42, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            StepUntil(controller, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss, 30, "CoinToss");
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "The coin toss must be admitted.");
            StepUntil(controller, static snapshot => snapshot.DownDistance.IsKickoff && snapshot.KickingTeam is not null &&
                snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap, 600, "KickoffSelection");

            const double frame = 1.0 / 60.0;
            // Headless runs skip the per-frame presenter; this is the same KickView + Preview it calls.
            ExhibitionKickPresentation view = controller.PreviewKickForCheck(KickKind.Kickoff);
            (float previewLean, _) = CheckKickoffTee(view, "before the kick");
            KickLiveSnapshot kickoff = controller.Match.PreviewLiveKickAlignment(KickKind.Kickoff) ??
                throw new InvalidOperationException("The authority must preview the kickoff alignment.");
            Dictionary<PlayerId, Vector3> waiting = view.AlignedActorPositions();
            Require(waiting.Count == 22, $"All 22 waiting players must stand on the alignment, found {waiting.Count}.");
            float alignmentGap = kickoff.Players.Players.Max(player =>
                waiting[player.PlayerId].DistanceTo(PracticeField.Point(player.PositionMeters with { Z = 0 })));
            Require(alignmentGap < 0.01f, $"The waiting unit must stand on the committed alignment (gap {alignmentGap:F3}).");

            // A different call at the same spot walks over; it never snaps.
            ExhibitionSnapshot snapshot = controller.Match.Snapshot;
            float worstStep = WalkTo(view, snapshot, KickKind.OnsideKick, frame, out int frames);
            Require(worstStep <= 9f * (float)frame + 0.01f,
                $"Changing the call must walk the unit (worst frame step {worstStep:F3} m).");
            WalkTo(view, snapshot, KickKind.Kickoff, frame, out int back);
            Dictionary<PlayerId, Vector3> settled = view.AlignedActorPositions();
            float resettled = kickoff.Players.Players.Max(player =>
                settled[player.PlayerId].DistanceTo(PracticeField.Point(player.PositionMeters with { Z = 0 })));
            Require(resettled < 0.01f, $"The unit must settle back on its alignment (gap {resettled:F3}).");

            // Capture pre-kick roster identities, uniforms and stances before the live swap.
            Dictionary<PlayerId, ContactActor> preKickActors = view.AlignedActorsForCheck();
            Dictionary<PlayerId, string> preKickStances = view.AlignedActorStances();
            Require(preKickActors.Count == 22, $"All 22 pre-kick actors must map by PlayerId (found {preKickActors.Count}).");
            Require(preKickStances.Count > 0 && preKickStances.ContainsValue("KickoffReady"),
                "Pre-kick stances must include the kicker's ready stance before handoff.");

            // The live kick takes over where the waiting unit stood.
            TeamSide kicking = snapshot.KickingTeam!.Value;
            Require(controller.TrySubmitGameCommand(kicking, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4)), "The kickoff must be admitted.");
            controller.AdvanceOneTickPresentingForCheck();
            Require(controller.Match.Snapshot.KickLive is not null, "The kickoff must go live.");
            (float liveLean, float liveTipGap) = CheckKickoffTee(view, "during the live setup");
            Node3D world = controller.GetChildren().OfType<Node3D>()
                .LastOrDefault(static node => node.Name.ToString().Contains("ExhibitionPlayWorld", StringComparison.Ordinal)) ??
                throw new InvalidOperationException(
                    $"The live kick world must exist (children: {string.Join(",", controller.GetChildren().Select(static n => n.Name.ToString()))}).");
            Dictionary<PlayerId, ContactActor> live = ContactActor.FindInScene(world);
            foreach ((PlayerId id, ContactActor preActor) in preKickActors)
            {
                ContactActor liveActor = live[id];
                Require(liveActor.RosterIdentity?.RosterPlayer.PlayerId == preActor.RosterIdentity?.RosterPlayer.PlayerId,
                    $"Roster player identity must match across pre-kick and live actors for {id}.");
                Require(liveActor.JerseyNumber == preActor.JerseyNumber,
                    $"Jersey number must match across pre-kick and live actors for {id} ({preActor.JerseyNumber} vs {liveActor.JerseyNumber}).");
                Require(string.Equals(liveActor.RoleLabel, preActor.RoleLabel, StringComparison.Ordinal),
                    $"Role label must match across pre-kick and live actors for {id} ({preActor.RoleLabel} vs {liveActor.RoleLabel}).");
                Require(liveActor.UniformColorForCheck.IsEqualApprox(preActor.UniformColorForCheck),
                    $"Uniform color must match across pre-kick and live actors for {id}.");
            }

            foreach ((PlayerId id, string stance) in preKickStances)
            {
                ContactActor liveActor = live[id];
                Require(string.Equals(liveActor.SpecialStance, stance, StringComparison.Ordinal),
                    $"Live actor {id} must carry pre-kick stance '{stance}' (got '{liveActor.SpecialStance ?? "<none>"}').");
            }
            float handoffJump = 0;
            float rawGap = 0;
            float rawJump = 0;
            foreach ((PlayerId id, Vector3 shown) in settled)
            {
                ContactActor actor = live[id];
                handoffJump = MathF.Max(handoffJump, (actor.Root.Position - shown) with { Y = 0 } is var d ? d.Length() : 0);
                rawGap = MathF.Max(rawGap, actor.HandoffOffsetForCheck.Length());
                rawJump = MathF.Max(rawJump, (actor.Root.Position - actor.HandoffOffsetForCheck - shown) with { Y = 0 } is var r
                    ? r.Length() : 0);
            }

            // The first presented tick has eased one frame of the offset (and the kicker has taken a step): a few
            // centimetres of motion, never the jump to the live spot.
            Require(handoffJump < 0.05f && handoffJump < rawJump,
                $"Live actors must start where the waiting unit stood (jump {handoffJump:F3} m, unblended {rawJump:F3} m).");
            Dictionary<PlayerId, Vector3> last = live.ToDictionary(static pair => pair.Key,
                static pair => pair.Value.HandoffOffsetForCheck);
            float worstEase = 0;
            for (int tick = 0; tick < 30; tick++)
            {
                controller.AdvanceOneTickPresentingForCheck();
                foreach ((PlayerId id, ContactActor actor) in live)
                {
                    // Eased motion on top of the committed motion: the offset alone never moves faster than 5 m/s.
                    Vector3 eased = actor.HandoffOffsetForCheck;
                    worstEase = MathF.Max(worstEase, eased.DistanceTo(last[id]));
                    last[id] = eased;
                }
            }

            float residual = live.Values.Max(static actor => actor.HandoffOffsetForCheck.Length());
            Require(worstEase < 5f / 60f, $"The hand-off ease must stay gentle (worst {worstEase * 60:F2} m/s).");
            Require(residual < 0.02f, $"The hand-off offset must ease out within half a second (left {residual:F3} m).");

            // The tee stays under the ball until the foot arrives, then leaves the field with the kick.
            Require(view.TeeVisibleForCheck, "The kickoff tee must stay under the ball until the kick.");
            for (int tick = 0; tick < 60 && view.LiveSnapshotForCheck?.Ball.InFlight != true; tick++)
            {
                controller.AdvanceOneTickPresentingForCheck();
            }

            Require(view.LiveSnapshotForCheck?.Ball.InFlight == true && !view.TeeVisibleForCheck,
                "The kickoff tee must leave the field once the kick is away.");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_KICKOFF_TEE_OK preview_lean_deg={previewLean:F1} live_lean_deg={liveLean:F1} " +
                $"tip_gap_m={liveTipGap:F3} tee_leaves_at_launch=yes"));
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_SPECIAL_TEAMS_HANDOFF_OK aligned=22 walk={frames}+{back}frames worstStep={worstStep:F3} " +
                $"unblended={rawJump:F3} jump={handoffJump:F3} eased={rawGap:F3} easeSpeed={worstEase * 60:F2} residual={residual:F3}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static void CheckScoredKickFollowThrough(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        RulesetDefinition rules = RulesetCatalog.Pro2025;
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Human, ControlMode.Human,
            rules, Seed: 45, QuarterLengthSeconds: 300, OvertimeEnabled: false);
        var down = new DownDistanceState(4, 10, 80, 90, false, 0, false, false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default,
            new MainMenuRouter.ReviewForcedSeries(rules, down));
        host.AddChild(controller);
        controller.SetProcess(false);
        try
        {
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 30, "field-goal coin toss");
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "The field-goal toss must be admitted.");
            StepUntil(controller, static s => s.DownDistance.IsKickoff && s.KickingTeam is not null &&
                s.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap, 600, "field-goal opening kickoff");
            Require(controller.TrySubmitGameCommand(controller.Match.Snapshot.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Kickoff, 0.94f, 0f, MathF.PI / 4)), "The fixture kickoff must be admitted.");
            StepUntil(controller, static s => !s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection, 3000,
                "field-goal scrimmage call");
            TeamSide offense = controller.Match.Snapshot.Possession;
            TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            Require(controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-slants"), "The field-goal placeholder offense must be admitted.");
            controller.AdvanceOneAuthoritativeTick();
            Require(controller.TrySubmitGameCommand(defense, ExhibitionCommandKind.SelectDefensePlay,
                playId: "cover3"), "The field-goal safe look must be admitted.");
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.PreSnap, 120, "field-goal presnap");
            Require(controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.FieldGoal, 0.95f, 0f, 0.56f)), "The field-goal kick must be admitted.");

            controller.AdvanceOneTickPresentingForCheck();
            bool checkedSpot = false;
            for (int tick = 0; tick < 420 && controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
            {
                controller.StepKickPresentationForCheck(StepSeconds);
                if (!checkedSpot && controller.KickPresentationForCheck is { } holding &&
                    holding.LiveSnapshotForCheck is { Phase: KickLivePhase.Setup, ElapsedTicks: >= 60 } setup)
                {
                    Vector3 spot = PracticeField.Point(setup.Ball.PositionMeters) with { Y = 0 };
                    Vector3 drawn = holding.BallPositionForCheck;
                    float groundGap = (drawn with { Y = 0 }).DistanceTo(spot);
                    Require(groundGap < 0.001f && holding.StrikePoint is { } strike && strike.DistanceTo(drawn) < 0.001f,
                        "The held ball and the kicker's target must share the committed spot.");
                    GD.Print(FormattableString.Invariant($"OPENGRIDIRON_PLACE_SPOT_OK ground_gap_m={groundGap:F3}"));
                    checkedSpot = true;
                }
            }

            Require(checkedSpot, "The field-goal fixture must reach the hold before the strike.");

            ExhibitionSnapshot whistle = controller.Match.Snapshot;
            Require(whistle.KickLive?.Outcome?.ResultKind == KickResultKind.Good &&
                whistle.Phase == ExhibitionPhase.DeadBall && whistle.KickLive.Ball.PositionMeters.Z > rules.CrossbarHeightMeters,
                "The made kick must become dead while the ball is above the bar.");
            Require(controller.ResultCueHistoryForCheck.Any(cue => cue.Category == ResultCueCategory.FieldGoalGood),
                "The good result cue must appear at the crossbar crossing.");
            ExhibitionKickPresentation view = controller.KickPresentationForCheck ??
                throw new InvalidOperationException("The live kick view must still be active.");
            Vector3 crossing = view.BallPositionForCheck;
            Require(crossing.DistanceTo(PracticeField.Point(whistle.KickLive!.Ball.PositionMeters)) < 0.001f,
                "The dead flight must start at the committed crossing point.");

            controller.StepKickPresentationForCheck(StepSeconds);
            ExhibitionSnapshot scored = controller.Match.Snapshot;
            Require(scored.GameTick.Value == whistle.GameTick.Value + 1 && scored.LastKick?.ResultKind == KickResultKind.Good &&
                scored.Score.HomeScore + scored.Score.AwayScore == whistle.Score.HomeScore + whistle.Score.AwayScore + 3,
                "Points must publish on the next authority tick while the flight is still visible.");
            float lowest = view.BallPositionForCheck.Y;
            float rebound = 0;
            int frames = 1;
            while (controller.IsPresentingKickForCheck && frames++ < 420)
            {
                controller.StepKickPresentationForCheck(StepSeconds);
                if (controller.IsPresentingKickForCheck)
                {
                    Require(controller.Match.Snapshot.GameTick == scored.GameTick, "The bounce must remain presentation-only.");
                    float height = view.BallPositionForCheck.Y;
                    lowest = Math.Min(lowest, height);
                    if (lowest < FootballProperties.Reference.RadiusMeters + 0.12f)
                    {
                        rebound = Math.Max(rebound, height - lowest);
                    }
                }
            }

            Require(!controller.IsPresentingKickForCheck, "The scored kick beat must hand off to the next play.");
            Require(rebound > 0.05f, $"The scored ball must drop to the turf and bounce (rebound {rebound:F3} m).");

            // Item 11: after a made field goal, transitioning to the next kickoff establishes behind an opaque
            // broadcast fade with all 22 actors already set, then fades smoothly in with zero actor pop.
            StepUntil(controller, static s => s.DownDistance.IsKickoff && s.KickingTeam is not null &&
                s.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap, 600, "post-FG kickoff selection");
            ExhibitionSnapshot nextSnapshot = controller.Match.Snapshot;
            ExhibitionKickPresentation nextKickoff = controller.PreviewKickForCheck(KickKind.Kickoff);
            Require(nextKickoff.KickoffFadeActiveForCheck && nextKickoff.KickoffFadeAlphaForCheck >= 0.99f,
                $"Next kickoff cut must be hidden behind an opaque broadcast fade (active={nextKickoff.KickoffFadeActiveForCheck}, alpha={nextKickoff.KickoffFadeAlphaForCheck:F2}).");
            Vector3[] setPositions = nextKickoff.ActorPositionsForCheck();
            float worstRevealMove = 0f;
            for (int f = 0; f < 40; f++)
            {
                nextKickoff.Preview(nextSnapshot, KickKind.Kickoff, StepSeconds);
                Vector3[] now = nextKickoff.ActorPositionsForCheck();
                for (int i = 0; i < now.Length; i++)
                {
                    worstRevealMove = MathF.Max(worstRevealMove, (now[i] - setPositions[i]) with { Y = 0 } is var d ? d.Length() : 0f);
                }
            }

            Require(!nextKickoff.KickoffFadeActiveForCheck && nextKickoff.KickoffFadeAlphaForCheck <= 0.01f,
                $"The kickoff broadcast fade must clear smoothly (alpha={nextKickoff.KickoffFadeAlphaForCheck:F2}).");
            Require(worstRevealMove < 0.01f,
                $"Actors must stay set during the kickoff fade reveal (moved {worstRevealMove:F3} m).");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_GOOD_KICK_CROSSING_OK height_m={crossing.Y:F2} rebound_m={rebound:F2} hold_s={frames * StepSeconds:F2} next_kickoff_fade_ok=true"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// Switching to an onside call walks the unit at bounded speed and kicking mid-glide (with > 2.5 m remaining)
    /// eases the full remainder without any single-frame actor jump over 0.35 m.
    /// </summary>
    private static void CheckOnsideMidGlideHandoff(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Human, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 43, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            StepUntil(controller, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss, 30, "OnsideCoinToss");
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "The onside coin toss must be admitted.");
            StepUntil(controller, static snapshot => snapshot.DownDistance.IsKickoff && snapshot.KickingTeam is not null &&
                snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap, 600, "OnsideKickoffSelection");

            const float maxFrameMove = 0.35f;
            ExhibitionSnapshot snapshot = controller.Match.Snapshot;
            ExhibitionKickPresentation view = controller.PreviewKickForCheck(KickKind.Kickoff);
            KickLiveSnapshot kickoff = controller.Match.PreviewLiveKickAlignment(KickKind.Kickoff) ??
                throw new InvalidOperationException("The authority must preview the kickoff alignment.");

            // Walk halfway toward the onside alignment (0.5 s = 30 frames), then start walking back to Kickoff
            // so the committed Kickoff roster is active while multiple players are still > 2.5 m from their spots.
            Vector3[] previous = view.ActorPositionsForCheck();
            float worstPreviewStep = 0f;
            for (int f = 0; f < 30; f++)
            {
                view.Preview(snapshot, KickKind.OnsideKick, StepSeconds);
                Vector3[] now = view.ActorPositionsForCheck();
                for (int i = 0; i < now.Length; i++)
                {
                    worstPreviewStep = MathF.Max(worstPreviewStep, (now[i] - previous[i]) with { Y = 0 } is var d ? d.Length() : 0f);
                }

                previous = now;
            }

            view.Preview(snapshot, KickKind.Kickoff, StepSeconds);
            Vector3[] afterSwitch = view.ActorPositionsForCheck();
            for (int i = 0; i < afterSwitch.Length; i++)
            {
                worstPreviewStep = MathF.Max(worstPreviewStep, (afterSwitch[i] - previous[i]) with { Y = 0 } is var d ? d.Length() : 0f);
            }

            Require(worstPreviewStep <= maxFrameMove,
                $"Mid-glide preview call change must not pop (worst frame step {worstPreviewStep:F3} m).");

            Dictionary<PlayerId, Vector3> midGlide = view.AlignedActorPositions();
            float maxGapBeforeKick = kickoff.Players.Players.Max(player =>
                midGlide[player.PlayerId].DistanceTo(PracticeField.Point(player.PositionMeters with { Z = 0 })));
            Require(maxGapBeforeKick > 2.5f,
                $"Mid-glide handoff check requires a gap larger than 2.5 m (got {maxGapBeforeKick:F2} m).");

            // Start the live kick while the unit is still > 2.5 m away: the full gap must ease without popping.
            TeamSide kicking = snapshot.KickingTeam!.Value;
            Require(controller.TrySubmitGameCommand(kicking, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4)), "The mid-glide kickoff must be admitted.");
            controller.AdvanceOneTickPresentingForCheck();
            Require(controller.Match.Snapshot.KickLive is not null, "The mid-glide kickoff must go live.");
            Node3D world = controller.GetChildren().OfType<Node3D>()
                .LastOrDefault(static node => node.Name.ToString().Contains("ExhibitionPlayWorld", StringComparison.Ordinal)) ??
                throw new InvalidOperationException("The live kick world must exist for mid-glide handoff.");
            Dictionary<PlayerId, ContactActor> live = ContactActor.FindInScene(world);

            float maxInitialOffset = live.Values.Max(static actor => actor.HandoffOffsetForCheck.Length());
            Require(maxInitialOffset > 2.5f,
                $"Large (> 2.5 m) handoff gaps must be eased, not cut off (max offset {maxInitialOffset:F2} m).");

            float worstHandoffStep = 0f;
            Dictionary<PlayerId, Vector3> lastPos = midGlide;
            foreach ((PlayerId id, ContactActor actor) in live)
            {
                worstHandoffStep = MathF.Max(worstHandoffStep, (actor.Root.Position - lastPos[id]) with { Y = 0 } is var d ? d.Length() : 0f);
                lastPos[id] = actor.Root.Position;
            }

            for (int tick = 0; tick < 90; tick++)
            {
                controller.AdvanceOneTickPresentingForCheck();
                foreach ((PlayerId id, ContactActor actor) in live)
                {
                    Vector3 pos = actor.Root.Position;
                    worstHandoffStep = MathF.Max(worstHandoffStep, (pos - lastPos[id]) with { Y = 0 } is var d ? d.Length() : 0f);
                    lastPos[id] = pos;
                }
            }

            float remainingOffset = live.Values.Max(static actor => actor.HandoffOffsetForCheck.Length());
            Require(worstHandoffStep <= maxFrameMove,
                $"Mid-glide handoff and live start must keep every actor <= {maxFrameMove:F2} m/frame (worst {worstHandoffStep:F3} m).");
            Require(remainingOffset < 0.05f,
                $"Large handoff offsets must ease out smoothly (remaining {remainingOffset:F3} m).");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_SPECIAL_TEAMS_MIDGLIDE_OK gap={maxGapBeforeKick:F2} initialOffset={maxInitialOffset:F2} " +
                $"worstPreview={worstPreviewStep:F3} worstLive={worstHandoffStep:F3} remaining={remainingOffset:F3}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// The kickoff ball stands upright on the kicking tee: its long axis within 25 degrees of vertical, its lower
    /// tip on the tee top and the tee under it. Returns the lean and the tip-to-tee-top gap.
    /// </summary>
    private static (float Lean, float TipGap) CheckKickoffTee(ExhibitionKickPresentation view, string stage)
    {
        Require(view.TeeVisibleForCheck, $"The kickoff tee must stand under the ball {stage}.");
        float lean = Mathf.RadToDeg(view.BallLongAxisForCheck.AngleTo(Vector3.Up));
        lean = MathF.Min(lean, 180f - lean);
        Require(lean <= 25f, $"The kickoff ball must stand upright on the tee {stage} (lean {lean:F1} deg).");
        Vector3 tip = view.BallTipForCheck;
        Vector3 top = view.TeeTopForCheck;
        float tipGap = MathF.Abs(tip.Y - top.Y);
        float tipOffset = new Vector3(tip.X - top.X, 0, tip.Z - top.Z).Length();
        Require(tipGap < 0.02f && tipOffset < 0.02f,
            $"The ball's lower tip must rest on the tee top {stage} (gap {tipGap:F3} m, offset {tipOffset:F3} m).");
        return (lean, tipGap);
    }

    /// <summary>
    /// The punt ball is dropped onto the foot at the scheduled strike, then flies the committed flight. Once it is
    /// clear of the foot the drawn ball must sit within 0.15 m of the authoritative ball, from two ticks after the
    /// strike on.
    /// </summary>
    private static void CheckPuntBallTracksAuthority(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        RulesetDefinition rules = RulesetCatalog.Pro2025;
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Human,
            ControlMode.Human, rules, Seed: 45, QuarterLengthSeconds: 300, OvertimeEnabled: false);
        // Fourth and ten from the offense's own 40: a punt is the call.
        var down = new DownDistanceState(4, 10, 40, 50, false, 0, false, false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default,
            new MainMenuRouter.ReviewForcedSeries(rules, down));
        host.AddChild(controller);
        controller.SetProcess(false);
        try
        {
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 30, "punt coin toss");
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "The punt toss must be admitted.");
            StepUntil(controller, static s => s.DownDistance.IsKickoff && s.KickingTeam is not null &&
                s.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap, 600, "punt opening kickoff");
            Require(controller.TrySubmitGameCommand(controller.Match.Snapshot.KickingTeam!.Value,
                ExhibitionCommandKind.KickIntent, kick: new KickIntent(KickKind.Kickoff, 0.94f, 0f, MathF.PI / 4)),
                "The opening kickoff must be admitted.");
            StepUntil(controller, static s => !s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection,
                3000, "punt scrimmage call");
            TeamSide offense = controller.Match.Snapshot.Possession;
            TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            Require(controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-slants"), "The offense must be admitted.");
            controller.AdvanceOneAuthoritativeTick();
            Require(controller.TrySubmitGameCommand(defense, ExhibitionCommandKind.SelectDefensePlay,
                playId: "cover3"), "The defense must be admitted.");
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.PreSnap, 120, "punt presnap");
            Require(controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Punt, 0.9f, 0f, MathF.PI / 4)), "The punt must be admitted.");

            controller.AdvanceOneTickPresentingForCheck();
            int strike = LiveKickPlay.ScheduledStrikeTick(KickKind.Punt, skilled: true);
            int launch = -1;
            float atLaunch = float.NaN;
            float afterOne = float.NaN;
            float afterTwo = float.NaN;
            float worstAfterTwo = 0;
            float worstBackstep = 0;
            Vector3? previousDrawn = null;
            for (int frame = 0; frame < 1200 && controller.IsPresentingKickForCheck; frame++)
            {
                controller.StepKickPresentationForCheck(StepSeconds);
                ExhibitionKickPresentation? shownView = controller.KickPresentationForCheck;
                if (shownView is null || shownView.LiveSnapshotForCheck is not { } shown ||
                    shown.Phase == KickLivePhase.Setup)
                {
                    continue;
                }

                if (launch < 0 && shown.Ball.InFlight)
                {
                    launch = shown.ElapsedTicks;
                }

                // A ball in the returner's hands is drawn at the grip, not at the flight, and so is a fair catch: the
                // authority stops that one in the air at the whistle.
                if (launch < 0 || shown.Ball.Carrier is not null || shown.Outcome is not null)
                {
                    continue;
                }

                int after = shown.ElapsedTicks - launch;
                Vector3 drawn = shownView.BallPositionForCheck;
                float error = (drawn - PracticeField.Point(shown.Ball.PositionMeters)).Length();
                if (previousDrawn is { } before)
                {
                    // Measured, not asserted: the first tick after the strike may step the drawn ball back
                    // (see PuntBlendMeters).
                    worstBackstep = MathF.Max(worstBackstep, (before.X - drawn.X) * shownView.KickDirection);
                }

                previousDrawn = drawn;
                if (after == 0)
                {
                    atLaunch = error;
                }
                else if (after == 1)
                {
                    afterOne = error;
                }

                if (after >= 2)
                {
                    afterTwo = float.IsNaN(afterTwo) ? error : afterTwo;
                    worstAfterTwo = MathF.Max(worstAfterTwo, error);
                }
            }

            Require(launch == strike, $"The punt must launch on the scheduled strike tick {strike} (launched on {launch}).");
            Require(!float.IsNaN(afterTwo) && afterTwo <= 0.15f && worstAfterTwo <= 0.15f,
                $"The drawn punt ball must sit within 0.15 m of the authority from two ticks after the strike " +
                $"(error {afterTwo:F3} m, worst {worstAfterTwo:F3} m).");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_PUNT_BALL_AUTHORITY_OK launch_tick={launch} error_launch_m={atLaunch:F3} " +
                $"error_plus1_m={afterOne:F3} error_plus2_m={afterTwo:F3} worst_after_plus2_m={worstAfterTwo:F3} " +
                $"worst_backstep_m={worstBackstep:F3}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static float WalkTo(ExhibitionKickPresentation view, ExhibitionSnapshot snapshot, KickKind kind, double frame,
        out int frames)
    {
        Vector3[] before = view.ActorPositionsForCheck();
        float worst = 0;
        frames = 0;
        view.Preview(snapshot, kind, frame);
        do
        {
            Vector3[] now = view.ActorPositionsForCheck();
            for (int i = 0; i < now.Length; i++)
            {
                worst = MathF.Max(worst, (now[i] - before[i]) with { Y = 0 } is var d ? d.Length() : 0);
            }

            before = now;
            frames++;
            Require(frames < 1200, $"The unit must finish walking to the {kind} alignment.");
            view.Preview(snapshot, kind, frame);
        }
        while (view.GlidingForCheck);

        return worst;
    }

    private static void StepUntil(ExhibitionController controller, Func<ExhibitionSnapshot, bool> predicate,
        int maximumTicks, string label)
    {
        for (int tick = 0; tick < maximumTicks; tick++)
        {
            if (predicate(controller.Match.Snapshot))
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException($"Timed out waiting for '{label}' (phase {controller.Match.Snapshot.Phase}).");
    }

    private static void CheckStrike(Node3D scene, string name, FieldPoint kicker, double heading, FieldPoint ball,
        int direction, bool placeBody, float speed)
    {
        var velocity = new FieldPoint(speed * (float)Math.Cos(heading), speed * (float)Math.Sin(heading), 0);
        var pose = new PlayerSnapshot(new EntityId(1), new PlayerId(1), new TeamId(1), kicker, velocity, heading);
        var actor = new ContactActor(scene, pose, Colors.White, allowRig: true, 1.86f, 0.31f, "K");
        try
        {
            Require(actor.HasRig, "The kick pose check needs the rigged athlete.");
            actor.UpdatePose(pose, pose, 1);
            PlayerSnapshot before = new(pose.EntityId, pose.PlayerId, pose.TeamId,
                kicker - velocity * StepSeconds, velocity, heading);
            actor.UpdateMotion(PracticeMotion.From(before, pose, StepSeconds, LocomotionProfiles.WideReceiver), snap: true);
            var skeleton = (Skeleton3D)actor.Root.FindChildren("*", "Skeleton3D", owned: false).Single();
            var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
            ExhibitionKickLeg leg = ExhibitionKickLeg.Attach(actor.Root) ??
                throw new InvalidOperationException("The kick leg must attach to the rig.");
            Vector3 ballWorld = PracticeField.Point(ball);
            var aim = new Vector3(direction, 0, 0);
            leg.Swing = 1;
            leg.Ball = ballWorld;
            leg.Aim = aim;
            leg.PlaceBody = placeBody;
            leg.ContactPhase = ExhibitionKickLeg.LiveContactPhase;
            Vector3 left = Vector3.Up.Cross(aim).Normalized();

            float contactGap = float.NaN;
            float plantLeft = float.NaN;
            float plantAhead = float.NaN;
            float plantHeight = float.NaN;
            float chestForward = float.NaN;
            float chestUp = float.NaN;
            float backswingBehind = float.NaN;
            float backswingHeight = float.NaN;
            float followAhead = float.NaN;
            float followHeight = float.NaN;
            float worstJump = 0;
            Vector3? previousStrike = null;
            for (int tick = 1; tick < WindowTicks; tick++)
            {
                leg.Phase = tick / (float)WindowTicks;
                skeleton.ResetBonePoses();
                player.Advance(StepSeconds);
                leg._ProcessModificationWithDelta(StepSeconds);
                Vector3 strike = leg.StrikePointForCheck;
                Vector3 relative = strike - ballWorld;
                if (previousStrike is { } last)
                {
                    worstJump = MathF.Max(worstJump, strike.DistanceTo(last));
                }

                previousStrike = strike;
                if (tick == 7)
                {
                    backswingBehind = -relative.Dot(aim);
                    backswingHeight = strike.Y;
                }

                if (tick == ContactTick)
                {
                    contactGap = relative.Length();
                    Vector3 plant = leg.PlantAnkleForCheck - ballWorld;
                    plantLeft = plant.Dot(left);
                    plantAhead = plant.Dot(aim);
                    plantHeight = leg.PlantAnkleForCheck.Y;
                    chestForward = leg.ChestUpForCheck.Dot(aim);
                    chestUp = leg.ChestUpForCheck.Y;
                }

                if (tick == 27)
                {
                    followAhead = relative.Dot(aim);
                    followHeight = strike.Y;
                }
            }

            string report = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{name}: contact={contactGap:F3} plant(left={plantLeft:F2} ahead={plantAhead:F2} h={plantHeight:F2}) " +
                $"chest(fwd={chestForward:F2} up={chestUp:F2}) back(behind={backswingBehind:F2} h={backswingHeight:F2}) " +
                $"follow(ahead={followAhead:F2} h={followHeight:F2}) jump={worstJump:F3}");
            GD.Print("OPENGRIDIRON_KICK_POSE " + report);
            Require(contactGap < 0.10f, $"The kicking foot must meet the ball at the strike. {report}");
            Require(placeBody ? plantLeft is > 0.12f and < 0.40f : plantLeft is > -0.05f and < 0.45f,
                $"The plant foot must set beside the ball on the kicker's left. {report}");
            Require(!placeBody || plantAhead is > -0.30f and < 0.15f, $"The plant foot must be level with the ball. {report}");
            Require(plantHeight < 0.16f, $"The plant foot must be on the turf. {report}");
            Require(chestForward < 0.05f && chestUp > 0.9f,
                $"The torso must be upright or slightly back at contact, not tipped over the ball. {report}");
            Require(backswingBehind > 0.15f && backswingHeight > 0.30f, $"The leg must cock behind before the strike. {report}");
            // A place kick drives through the ball; a punt's leg swings up past the drop point, above the waist.
            Require(placeBody ? followAhead > 0.30f && followHeight > 0.70f : followAhead > -0.05f && followHeight > 1.10f,
                $"The follow-through must finish up and through. {report}");
            // A real instep is moving 20-25 m/s at contact: about 0.4 m per 60 Hz tick, no more.
            // A punter's instep is a little faster still, nearer 28 m/s.
            Require(worstJump < 0.50f, $"The kicking foot must sweep, not teleport, between ticks. {report}");
        }
        finally
        {
            actor.Root.QueueFree();
        }
    }

    /// <summary>
    /// Every authored kick, off either foot, where the simulation really has the kicker on the strike: the instep is on
    /// the ball before anything corrects it, the plant foot is on the turf, and the leg goes back and through.
    /// </summary>
    private static void CheckAuthoredKicks(Node3D scene)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        (KickKind Kind, string[] Clips)[] kicks =
        [
            (KickKind.FieldGoal, ["KickFieldGoalShort", "KickFieldGoalStandard", "KickFieldGoalLong", "KickFieldGoalMax", "KickFieldGoalRushed"]),
            (KickKind.Kickoff, ["KickoffStandard", "KickoffDeep", "KickoffCornerRight", "KickoffCornerLeft", "KickoffSquib"]),
            (KickKind.OnsideKick, ["KickoffOnside"]),
            (KickKind.Punt, ["PuntStandard", "PuntPooch", "PuntCornerRight", "PuntCornerLeft", "PuntPressure"])
        ];
        float worstGap = 0f;
        int checkedKicks = 0;
        foreach ((KickKind kind, string[] clips) in kicks)
        {
            foreach (bool left in new[] { false, true })
            {
                TeamDefinition kicking = catalog.Teams[0];
                kicking = kicking with { Roster = [.. kicking.Roster.Select(man => man with { LeftFooted = man.Kicker is not null && left })] };
                const float line = 9.144f;
                float spot = kind == KickKind.Punt ? line - 14 * 0.9144f : kind == KickKind.FieldGoal ? line - 7 * 0.9144f : line;
                using var play = new LiveKickPlay(new KickLiveStart(new MatchId(1), kind, TeamSide.Home, kicking, catalog.Teams[1], 1, spot, line,
                    new KickIntent(kind, 0.8f, 0f, kind == KickKind.OnsideKick ? 0.15f : 0.7f), RulesetCatalog.Pro2025, 7, 0) { SkilledMovement = true, Snap = SnapKind.Clean });
                while (play.Snapshot.ElapsedTicks < play.Snapshot.Operation!.StrikeTick)
                {
                    play.Advance();
                }

                KickLiveSnapshot struck = play.Snapshot;
                PlayerSnapshot kicker = struck.Players.Players.First(man => man.PlayerId == struck.Operation!.Kicker);
                Vector3 ball = PracticeField.Point(struck.Ball.PositionMeters);
                foreach (string name in clips)
                {
                    string clip = KickMotion.Footed(name, left);
                    var actor = new ContactActor(scene, kicker, Colors.White, allowRig: true, 1.914f, 0.31f, "K");
                    try
                    {
                        Require(actor.HasClip(clip), $"The library must have {clip}.");
                        actor.UpdatePose(kicker, kicker, 1);
                        var skeleton = (Skeleton3D)actor.Root.FindChildren("*", "Skeleton3D", owned: false).Single();
                        var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
                        KickContactModifier foot = KickContactModifier.Attach(actor.Root, left) ?? throw new InvalidOperationException("The kick needs a leg.");
                        float contact = ClipMarkers.Seconds(clip, "Contact");
                        actor.PlayBodyClip(clip, 0f, 0f);

                        // Hips, instep and plant ankle against the ball: to the kicker's left, up, ahead.
                        (Vector3 Instep, float Plant) Pose(float seconds)
                        {
                            player.Seek(seconds, update: true);
                            Vector3 ankle = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(skeleton.FindBone(left ? "Foot.R" : "Foot.L")).Origin;
                            return (foot.Instep() - ball, ankle.Y);
                        }

                        (Vector3 strike, float plant) = Pose(contact);
                        Vector3 miss = strike - (kind == KickKind.Punt ? new Vector3(0f, -0.115f, 0f) : new Vector3(-0.105f, -0.01f, 0f));
                        Vector3 back = Pose(contact - 5 * StepSeconds).Instep, through = Pose(ClipMarkers.Seconds(clip, "Follow")).Instep;
                        string report = FormattableString.Invariant($"{clip}: miss={miss.Length():F3} plant_ankle={plant:F3} back={back.X:F2},{back.Y:F2} follow={through.X:F2},{through.Y:F2}");
                        Require(miss.Length() < 0.05f, $"The instep must be on the ball at the strike by itself. {report}");
                        Require(plant is > 0.05f and < 0.17f, $"He must be standing on his plant foot. {report}");
                        Require(back.X < -0.55f && back.X < strike.X, $"The leg must come from behind. {report}");
                        // A place kick drives through the ball; a punt swings up past where it was.
                        Require(kind == KickKind.Punt ? through.Y > strike.Y + 0.35f : through.X > strike.X + 0.12f && through.Y > strike.Y + 0.10f,
                            $"The leg must go through and up. {report}");
                        worstGap = MathF.Max(worstGap, miss.Length());
                        checkedKicks++;
                    }
                    finally
                    {
                        scene.RemoveChild(actor.Root);
                        actor.Root.QueueFree();
                    }
                }
            }
        }

        GD.Print(FormattableString.Invariant($"OPENGRIDIRON_AUTHORED_KICKS_OK clips={checkedKicks} worst_miss_m={worstGap:F3}"));
    }

    /// <summary>The holder's glove reaches the point-down ball from the committed kneeling alignment.</summary>
    private static void CheckHolder(Node3D scene, int direction)
    {
        Quaternion hold = ExhibitionKickPresentation.HoldRotation(direction);
        Vector3 along = (hold * Vector3.Right).Normalized();
        Vector3 laces = (hold * Vector3.Up).Normalized();
        var aim = new Vector3(direction, 0, 0);
        float tilt = Mathf.RadToDeg(along.AngleTo(Vector3.Up));
        Require(tilt is > 6f and < 18f && along.Dot(aim) < 0,
            $"The held ball must stand point-down with its top tilted back toward the kicker (tilt {tilt:F1} deg).");
        Require(laces.Dot(aim) > 0.9f, "The held ball's laces must face the goal.");

        double heading = direction > 0 ? 0 : -Math.PI;
        var spot = new FieldPoint(0, 0, 0);
        var holderAt = new FieldPoint(-direction * 0.15f, -direction * 0.70f, 0);
        var pose = new PlayerSnapshot(new EntityId(2), new PlayerId(2), new TeamId(1), holderAt, default, heading);
        var actor = new ContactActor(scene, pose, Colors.White, allowRig: true, 1.80f, 0.30f, "H");
        try
        {
            Require(actor.HasRig, "The holder check needs the rigged athlete.");
            actor.UpdatePose(pose, pose, 1);
            actor.SetSpecialStance(ContactAnimationPlan.HolderKneel);
            actor.SetSpecialHoldTip(ExhibitionKickPresentation.HoldTip(spot, direction));
            actor.UpdateMotion(PracticeMotion.From(pose, pose, StepSeconds, LocomotionProfiles.WideReceiver), snap: true);
            actor.PlaySpecialTeamsAction(ContactAnimationPlan.HolderPlace, 50f / 60f);
            var player = (AnimationPlayer)actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
            PlayerHands hands = actor.Hands ?? throw new InvalidOperationException("The holder needs rigged hands.");
            for (int step = 0; step < 8; step++)
            {
                // Past the 0.06 s blend into the hold.
                actor.AdvanceAnimation(StepSeconds);
                player.Advance(StepSeconds);
            }

            // This synchronous fixture does not run a scene frame. Evaluate the hand modifier after the clip.
            hands._ProcessModificationWithDelta(StepSeconds);
            Vector3 center = PracticeField.Point(spot) + Vector3.Up * 0.14f * MathF.Cos(ExhibitionKickPresentation.HoldTiltRadians);
            Vector3 top = center + along * 0.14f;
            float palmGap = hands.Palm(right: false).DistanceTo(top);
            float fingerGap = hands.HoldFingertip.DistanceTo(top);
            string side = direction > 0 ? "+x" : "-x";
            GD.Print(FormattableString.Invariant(
                $"OPENGRIDIRON_KICK_POSE holder{side}: clip={actor.PlayingClip} palm_gap_m={palmGap:F3} fingertip_gap_m={fingerGap:F3}"));
            Require(palmGap <= 0.12f && fingerGap <= 0.025f,
                $"The holder's glove must reach the ball tip (palm {palmGap:F3} m, fingertip {fingerGap:F3} m).");
        }
        finally
        {
            actor.Root.QueueFree();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

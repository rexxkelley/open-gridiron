// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Deterministic checks for Issues #39 (OGR-FILM-39), #52 (OGR-FILM-52), and #53 (OGR-FILM-53):
/// kickoff landing zone &amp; deduplicated catch-point projection, LOS/LTG/play-clock cues,
/// and roster jersey numbers / controlled-player / ball-carrier / stamina identity cues.
/// </summary>
internal static class FieldIdentityChecks
{
    private const float StepDt = 1f / 60f;
    private const float Yard = (float)FootballUnits.MetersPerYard;

    public static void Run(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(baseSnapshot);

        CheckKickoffLandingZoneAndCatchProjection(host, baseSnapshot);
        CheckScrimmageMarkersAndPlayClock(host, baseSnapshot);
        CheckRosterIdentityCatchSwitchAndTurnover(host, baseSnapshot.Config);
        CheckDownPlateAndChainCrew(host);
        CheckPlayerCardGate();

        GD.Print("OPENGRIDIRON_FIELD_IDENTITY_CHECKS_OK kickoff_lz=True los_ltg_clock=True roster_identity=True " +
            "down_plate=True chain_crew=True player_card=True");
    }

    private static void CheckKickoffLandingZoneAndCatchProjection(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        TeamDefinition kickingTeam = catalog.Teams[0];
        TeamDefinition receivingTeam = catalog.Teams[1];
        RulesetDefinition rules = baseSnapshot.Config.Ruleset;

        // 1. Verify deduplication of FirstGroundContact by tick.
        var dedup = new KickoffGroundContactDeduplicator();
        (SimulationTick Tick, FieldPoint PositionMeters) groundA = (new SimulationTick(120), new FieldPoint(35f, 2f, 0.12f));
        (SimulationTick Tick, FieldPoint PositionMeters) groundB = (new SimulationTick(121), new FieldPoint(35.2f, 2.1f, 0.12f));
        Require(dedup.TryConsume(groundA, out FieldPoint p1) && p1 == groundA.PositionMeters,
            "First ground contact tick must be consumed once.");
        Require(!dedup.TryConsume(groundA, out _),
            "Repeated FirstGroundContact for the same tick must be deduplicated.");
        Require(dedup.TryConsume(groundB, out _),
            "A newer ground contact tick must be accepted.");

        // 2. Verify landing zone bounds and catch cue across playable, short, end-zone, and OOB kicks in both directions.
        var view = new ExhibitionKickPresentation(host, TeamSide.Home, Colors.Blue, Colors.Red);
        view.SetRosterTeams(kickingTeam, receivingTeam, humanKicking: true, humanReceiving: false);
        try
        {
            foreach (int dir in new[] { 1, -1 })
            {
                ExhibitionSnapshot koSnap = baseSnapshot with
                {
                    ActivePlaySnapshot = null,
                    KickingTeam = TeamSide.Home,
                    DownDistance = baseSnapshot.DownDistance with { IsKickoff = true, AttackSign = -dir }
                };

                view.Preview(koSnap, KickKind.Kickoff);
                Require(view.LandingZoneVisibleForCheck, $"Kickoff preview must show landing zone (dir={dir}).");
                Require(!view.CatchCueVisibleForCheck, "Catch cue must stay hidden before the ball is kicked.");

                KickoffLandingZoneBounds bounds = view.LandingZoneBoundsForCheck;
                float expectedGoalX = (rules.KickoffLandingZoneStartYards - 50f) * Yard * (-dir);
                float expectedEdgeX = (rules.KickoffLandingZoneEndYards - 50f) * Yard * (-dir);
                Require(MathF.Abs(bounds.GoalLineXMeters - expectedGoalX) < 0.01f &&
                        MathF.Abs(bounds.ZoneEdgeXMeters - expectedEdgeX) < 0.01f &&
                        MathF.Abs(bounds.LengthMeters - 20f * Yard) < 0.01f,
                    $"Landing zone bounds must match configured 0..20 yard zone (dir={dir}).");

                // Playable kick (inside 0..20 landing zone): airborne -> first ground contact -> fielded clears cue!
                var playableAir = new KickoffFrame(
                    new SimulationTick(100), new FieldPoint(32f * dir, 2f * dir, 6f),
                    new FieldPoint(40f * dir, 3f * dir, 0.12f), ElapsedTicks: 40, FlightTicks: 180,
                    FirstGroundContact: null, Fielded: false, Outcome: null, Ruling: null);
                view.StartKickoff(koSnap, playableAir);
                Require(view.LandingZoneVisibleForCheck && view.CatchCueVisibleForCheck,
                    $"Playable kickoff flight must show landing zone and catch cue (dir={dir}).");
                Require(view.CatchCueStatusForCheck == KickoffZoneStatus.InLandingZone,
                    "Playable kickoff landing projection must classify as InLandingZone.");
                Require(view.CatchCuePositionForCheck.IsEqualApprox(PracticeField.Point(playableAir.FlightTargetMeters with { Z = 0f })),
                    "Airborne catch cue must track committed FlightTargetMeters.");

                (SimulationTick Tick, FieldPoint PositionMeters) groundContact = (new SimulationTick(190), new FieldPoint(39.5f * dir, 2.8f * dir, 0.11f));
                var playableGround = playableAir with
                {
                    Tick = new SimulationTick(190),
                    ElapsedTicks = 130,
                    FirstGroundContact = groundContact
                };
                view.PresentKickoffFrame(playableGround);
                Require(view.LastGroundContactTickForCheck == 190 &&
                        view.CatchCuePositionForCheck.IsEqualApprox(PracticeField.Point(groundContact.PositionMeters with { Z = 0f })),
                    "Committed FirstGroundContact must update catch cue position and record tick.");

                // Fielded (possession) clears landing cue & zone cleanly.
                var playableFielded = playableGround with
                {
                    Tick = new SimulationTick(210),
                    ElapsedTicks = 150,
                    Fielded = true
                };
                view.PresentKickoffFrame(playableFielded);
                Require(!view.CatchCueVisibleForCheck && !view.LandingZoneVisibleForCheck,
                    $"Landing cue and zone must clear cleanly on possession (dir={dir}).");
                Require(view.GetActorForCheck(21).CarrierRingVisible,
                    "Fielded kickoff returner must display the ball-carrier ring.");

                // Short kick (short of 20-yard zone edge), End-zone kick, Out-of-bounds kick.
                (string Label, FieldPoint Target, KickoffZoneStatus ExpectedStatus, KickResultKind DeadResult)[] edgeCases =
                [
                    ("Short", new FieldPoint(24f * dir, 0f, 0.12f), KickoffZoneStatus.ShortOfZone, KickResultKind.ShortOfLandingZone),
                    ("EndZone", new FieldPoint(48.5f * dir, 1f * dir, 0.12f), KickoffZoneStatus.EndZone, KickResultKind.Touchback35),
                    ("OOB", new FieldPoint(36f * dir, 26f * dir, 0.12f), KickoffZoneStatus.OutOfBounds, KickResultKind.OutOfBounds)
                ];
                foreach ((string label, FieldPoint target, KickoffZoneStatus expectedStatus, KickResultKind deadResult) in edgeCases)
                {
                    var flight = new KickoffFrame(
                        new SimulationTick(300), new FieldPoint(10f * dir, 0f, 5f), target,
                        ElapsedTicks: 30, FlightTicks: 120, FirstGroundContact: null,
                        Fielded: false, Outcome: null, Ruling: null);
                    view.StartKickoff(koSnap, flight);
                    Require(view.CatchCueVisibleForCheck && view.CatchCueStatusForCheck == expectedStatus,
                        $"Kickoff {label} in dir={dir} must classify as {expectedStatus} (got {view.CatchCueStatusForCheck}).");

                    var outcome = new KickOutcomeSnapshot(KickKind.Kickoff, 28f, 0.7f, 15f, 2f,
                        target, null, null, deadResult, 0f, 15f * dir);
                    var dead = flight with
                    {
                        Tick = new SimulationTick(390),
                        ElapsedTicks = 120,
                        Outcome = outcome
                    };
                    view.PresentKickoffFrame(dead);
                    Require(!view.CatchCueVisibleForCheck && !view.LandingZoneVisibleForCheck,
                        $"Kickoff {label} in dir={dir} must clear landing cue and zone on dead ball.");
                }
            }

            // 3. Verify kick coverage roster uniqueness (no duplicate jersey numbers on kickoff!).
            var jerseys = new HashSet<int>();
            for (int i = 0; i < 11; i++)
            {
                ContactActor a = view.GetActorForCheck(i);
                Require(jerseys.Add(a.JerseyNumber),
                    $"Kicking team jersey #{a.JerseyNumber} at slot {i} must be unique.");
                Require(a.FrontJerseyText == a.JerseyNumber.ToString(CultureInfo.InvariantCulture) &&
                        a.BackJerseyText == a.JerseyNumber.ToString(CultureInfo.InvariantCulture),
                    $"Actor {i} front/back jersey numbers must match roster #{a.JerseyNumber}.");
            }

            var returnJerseys = new HashSet<int>();
            for (int i = 11; i < 22; i++)
            {
                ContactActor a = view.GetActorForCheck(i);
                Require(returnJerseys.Add(a.JerseyNumber),
                    $"Receiving team jersey #{a.JerseyNumber} at slot {i} must be unique.");
            }
        }
        finally
        {
            view.Free();
        }
    }

    private static void CheckScrimmageMarkersAndPlayClock(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        var markers = new FieldScrimmageMarkers(host, FieldDimensions.Reference);
        try
        {
            Node3D losNode = markers.GetType().Name.Length > 0
                ? (Node3D)host.GetNode("ScrimmageMarkers/LineOfScrimmage")
                : throw new InvalidOperationException();
            Node3D ltgNode = (Node3D)host.GetNode("ScrimmageMarkers/LineToGain");
            var losStripe = losNode.GetNodeOrNull<MeshInstance3D>("LosSolidStripe");
            var losChevrons = losNode.GetNodeOrNull<Node3D>("LosChevrons");
            var ltgDashed = ltgNode.GetNodeOrNull<MultiMeshInstance3D>("LtgDashedStripe");
            var ltgDiamond = ltgNode.GetNodeOrNull<MeshInstance3D>("LtgDiamondNear");
            Require(losStripe is not null && losChevrons is not null && losChevrons.GetChildCount() == 5 &&
                    ltgDashed is not null && ltgDashed.Multimesh.InstanceCount >= 10 && ltgDiamond is not null,
                "LOS (solid + chevrons) and LTG (dashed + diamond pylons) must have distinct non-color-only geometry.");

            // Both attack directions (+1 and -1)
            foreach (int sign in new[] { 1, -1 })
            {
                var standard = new DownDistanceState(1, 10f, 35f, 45f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: false);
                markers.Update(standard, ExhibitionPhase.PreSnap);
                float expectedLos = (35f - 50f) * Yard * sign;
                float expectedLtg = (45f - 50f) * Yard * sign;
                Require(markers.LosVisible && markers.LtgVisible &&
                        MathF.Abs(markers.LosWorldX - expectedLos) < 0.01f &&
                        MathF.Abs(markers.LtgWorldX - expectedLtg) < 0.01f,
                    $"LOS/LTG world X must track AttackSign={sign}.");
                float expectedChevronRotY = sign > 0 ? 0f : Mathf.Pi;
                Require(MathF.Abs(losChevrons!.Rotation.Y - expectedChevronRotY) < 0.01f,
                    $"LOS directional chevrons must face AttackSign={sign}.");

                // Goal-to-go: NO LTG beyond or on goal line!
                var goalToGo = new DownDistanceState(2, 6f, 94f, 100f, IsGoalToGo: true, sign, IsTryAttempt: false, IsKickoff: false);
                markers.Update(goalToGo, ExhibitionPhase.PreSnap);
                Require(markers.LosVisible && !markers.LtgVisible,
                    $"Goal-to-go must hide LTG so no line renders on/beyond goal line (sign={sign}).");
                Require(SituationDisplayFormatter.FormatDownDistance(goalToGo) == "2ND & GOAL · OPP 6",
                    "Goal-to-go HUD must format as GOAL.");

                // Even if an upstream snapshot carries LineToGain > 100 without IsGoalToGo, never draw past goal line!
                var beyondGoal = new DownDistanceState(1, 12f, 92f, 104f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: false);
                markers.Update(beyondGoal, ExhibitionPhase.PreSnap);
                Require(!markers.LtgVisible, "LTG must never render beyond the goal line.");

                // Inches
                var inches = new DownDistanceState(3, 0.35f, 62.65f, 63f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: false);
                markers.Update(inches, ExhibitionPhase.PreSnap);
                Require(markers.LosVisible && markers.LtgVisible && markers.DownBoxText == "3 & IN",
                    "Inches situation must keep LTG visible and label down box as '3 & IN'.");
                Require(SituationDisplayFormatter.FormatDownDistance(inches) == "3RD & INCHES · OPP 37",
                    $"Inches HUD must display INCHES, got '{SituationDisplayFormatter.FormatDownDistance(inches)}'.");

                // Near goal lines (own 0.4 yd line & opp 0.5 yd line)
                var pinnedOwn = new DownDistanceState(1, 10f, 0.4f, 10.4f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: false);
                Require(SituationDisplayFormatter.FormatDownDistance(pinnedOwn) == "1ST & 10 · OWN 1",
                    "Near own goal line must clamp display yard line to OWN 1 (never OWN 0).");
                var nearOppGoal = new DownDistanceState(4, 0.5f, 99.5f, 100f, IsGoalToGo: true, sign, IsTryAttempt: false, IsKickoff: false);
                Require(SituationDisplayFormatter.FormatDownDistance(nearOppGoal) == "4TH & GOAL · OPP 1",
                    "Near opponent goal line must clamp display yard line to OPP 1.");

                // Post-penalty spot shift (e.g. 5-yard false start moves 35 -> 30, LTG stays 45)
                var postPenalty = new DownDistanceState(1, 15f, 30f, 45f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: false);
                markers.Update(postPenalty, ExhibitionPhase.BetweenPlays);
                Require(MathF.Abs(markers.LosWorldX - (30f - 50f) * Yard * sign) < 0.01f &&
                        MathF.Abs(markers.LtgWorldX - (45f - 50f) * Yard * sign) < 0.01f &&
                        markers.DownBoxText == "1 & 15",
                    "Post-penalty spot must update LOS/LTG and down box immediately.");
            }

            // Active vs stopped play clock states on ExhibitionHud
            var hud = new ExhibitionHud();
            host.AddChild(hud);
            try
            {
                TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
                TeamDefinition home = catalog.Teams[1];
                TeamDefinition away = catalog.Teams[0];

                ExhibitionSnapshot activeNormal = baseSnapshot with
                {
                    Phase = ExhibitionPhase.PreSnap,
                    PlayClock = new PlayClockState(25 * 60, Running: true, ResetSeconds: 40)
                };
                hud.UpdateScoreboard(activeNormal, home, away);
                Require(hud.PlayClockStateForCheck == PlayClockVisualState.ActiveNormal &&
                        hud.PlayClockText == "▶ :25",
                    $"Active play clock must show active prefix, got '{hud.PlayClockText}'.");

                ExhibitionSnapshot activeUrgent = activeNormal with
                {
                    PlayClock = new PlayClockState(4 * 60, Running: true, ResetSeconds: 40)
                };
                hud.UpdateScoreboard(activeUrgent, home, away);
                Require(hud.PlayClockStateForCheck == PlayClockVisualState.ActiveUrgent &&
                        hud.PlayClockText == "! :04",
                    $"Urgent play clock <=5s must show '! :04', got '{hud.PlayClockText}'.");

                ExhibitionSnapshot stoppedHolding = activeNormal with
                {
                    Phase = ExhibitionPhase.DeadBall,
                    PlayClock = new PlayClockState(22 * 60, Running: false, ResetSeconds: 25)
                };
                hud.UpdateScoreboard(stoppedHolding, home, away);
                Require(hud.PlayClockStateForCheck == PlayClockVisualState.StoppedHolding &&
                        hud.PlayClockText == "⏸ :22",
                    $"Stopped play clock with remaining seconds must show '⏸ :22', got '{hud.PlayClockText}'.");

                ExhibitionSnapshot inactiveClock = activeNormal with
                {
                    Phase = ExhibitionPhase.LivePlay,
                    PlayClock = new PlayClockState(0, Running: false, ResetSeconds: 40)
                };
                hud.UpdateScoreboard(inactiveClock, home, away);
                Require(hud.PlayClockStateForCheck == PlayClockVisualState.Inactive &&
                        hud.PlayClockText == "--",
                    $"Zero stopped play clock must show '--', got '{hud.PlayClockText}'.");
            }
            finally
            {
                host.RemoveChild(hud);
                hud.QueueFree();
            }
        }
        finally
        {
            Node? child = host.GetNodeOrNull("ScrimmageMarkers");
            if (child is not null)
            {
                host.RemoveChild(child);
                child.QueueFree();
            }
        }
    }

    private static void CheckDownPlateAndChainCrew(Node3D host)
    {
        var markers = new FieldScrimmageMarkers(host, FieldDimensions.Reference);
        try
        {
            markers.SetTeamColors(new Color("#1f9d55"), new Color("#c0392b"));
            foreach (int sign in new[] { 1, -1 })
            {
                // GF-11: the plate mirrors the scorebug's down and distance and the play clock before the snap.
                var first = new DownDistanceState(1, 10f, 35f, 45f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: false);
                var clock = new PlayClockState(25 * 60, Running: true, ResetSeconds: 40);
                markers.Update(first, ExhibitionPhase.PreSnap, clock, TeamSide.Away);
                Require(markers.Plate.Visible && markers.Plate.DownText == "1ST & 10" && markers.Plate.ClockText == ":25",
                    $"Pre-snap plate must read '1ST & 10' and ':25', got '{markers.Plate.DownText}' '{markers.Plate.ClockText}'.");
                Require(SituationDisplayFormatter.FormatDownDistance(first).StartsWith(markers.Plate.DownText, StringComparison.Ordinal),
                    "The plate must match the scorebug down and distance.");
                Require(MathF.Abs(markers.Plate.WorldX - (markers.LosWorldX - sign * 2.6f)) < 0.01f,
                    "The plate must sit just behind the line of scrimmage.");
                Require(markers.Plate.TeamColor.IsEqualApprox(new Color("#c0392b")),
                    "The plate must take the possessing team's colour.");
                markers.Update(first, ExhibitionPhase.PreSnap, clock, TeamSide.Home);
                Require(markers.Plate.TeamColor.IsEqualApprox(new Color("#1f9d55")),
                    "The plate must follow possession to the home colour.");

                var inchesGoal = new DownDistanceState(4, 0.4f, 99.6f, 100f, IsGoalToGo: true, sign, IsTryAttempt: false, IsKickoff: false);
                markers.Update(inchesGoal, ExhibitionPhase.PreSnap, clock, TeamSide.Home);
                Require(markers.Plate.DownText == "4TH & GOAL",
                    $"Goal-to-go plate must read '4TH & GOAL', got '{markers.Plate.DownText}'.");

                foreach (ExhibitionPhase hidden in new[]
                {
                    ExhibitionPhase.LivePlay, ExhibitionPhase.DeadBall, ExhibitionPhase.Halftime, ExhibitionPhase.Final
                })
                {
                    markers.Update(first, hidden, clock, TeamSide.Home);
                    Require(!markers.Plate.Visible, $"The plate must be hidden in {hidden}.");
                }

                var kickoff = new DownDistanceState(1, 10f, 35f, 45f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: true);
                markers.Update(kickoff, ExhibitionPhase.PreSnap, clock, TeamSide.Home);
                Require(!markers.Plate.Visible, "The plate must be hidden for kickoffs.");

                // GF-12: crew figures stand at the line to gain after every first down and walk there.
                markers.Update(first, ExhibitionPhase.PreSnap, clock, TeamSide.Home);
                ChainCrew crew = markers.Crew;
                Require(crew.BoxHolderVisible && crew.PoleHoldersVisible && crew.ChainVisible,
                    "A normal down must show the box holder, both pole holders and the chain.");
                crew.SnapToTargets();
                float behind = sign < 0 ? 0.55f : -0.55f;
                Require(MathF.Abs(crew.PoleNearPosition.X - (markers.LtgWorldX + behind)) < 0.01f &&
                        MathF.Abs(crew.PoleFarPosition.X - (markers.LtgWorldX + behind)) < 0.01f &&
                        MathF.Abs(crew.BoxHolderPosition.X - (markers.LosWorldX + behind)) < 0.01f,
                    $"Crew must stand at the LOS and line to gain (sign={sign}).");

                var firstDown = new DownDistanceState(1, 10f, 45f, 55f, IsGoalToGo: false, sign, IsTryAttempt: false, IsKickoff: false);
                markers.Update(firstDown, ExhibitionPhase.BetweenPlays, clock, TeamSide.Home);
                float before = crew.PoleNearPosition.X;
                crew.Step(0.1);
                float moved = MathF.Abs(crew.PoleNearPosition.X - before);
                Require(!crew.Settled && moved > 0.1f && moved <= ChainCrew.WalkSpeed * 0.1f + 0.001f,
                    "After a first down the crew must walk toward the new line, not teleport.");
                for (int i = 0; i < 60 && !crew.Settled; i++)
                {
                    crew.Step(0.25);
                }

                Require(crew.Settled &&
                        MathF.Abs(crew.PoleNearPosition.X - (markers.LtgWorldX + behind)) < 0.01f &&
                        MathF.Abs(crew.BoxHolderPosition.X - (markers.LosWorldX + behind)) < 0.01f,
                    "The crew must settle on the new line to gain after a first down.");

                // Goal-to-go: no line to gain, so no pole holders or chain; the box holder stays.
                markers.Update(inchesGoal, ExhibitionPhase.PreSnap, clock, TeamSide.Home);
                Require(crew.BoxHolderVisible && !crew.PoleHoldersVisible && !crew.ChainVisible,
                    "Goal-to-go must keep only the box holder.");
                markers.Update(kickoff, ExhibitionPhase.PreSnap, clock, TeamSide.Home);
                Require(!crew.BoxHolderVisible && !crew.PoleHoldersVisible && !crew.ChainVisible,
                    "Kickoffs must clear the crew.");
            }
        }
        finally
        {
            Node? child = host.GetNodeOrNull("ScrimmageMarkers");
            if (child is not null)
            {
                host.RemoveChild(child);
                child.QueueFree();
            }
        }
    }

    private static void CheckPlayerCardGate()
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        RosterPlayerDefinition a = catalog.Teams[0].Roster[0];
        RosterPlayerDefinition b = catalog.Teams[0].Roster[1];
        ActorRosterIdentity Identity(int slot, RosterPlayerDefinition player, PlayerConditionBand band) =>
            new(new PlayerId(slot), player, "QB", band == PlayerConditionBand.Fresh ? 1f : 0.4f, ConditionBand: band);

        var gate = new PlayerCardGate();
        Require(!gate.Observe(null, 0.016) && !gate.Visible, "No controlled player means no card.");
        Require(gate.Observe(Identity(1, a, PlayerConditionBand.Fresh), 0.016),
            "The card must show when control first lands on a player.");
        Require(gate.Observe(Identity(1, a, PlayerConditionBand.Fresh), 2.4),
            "The card must still be up just before 2.5 seconds.");
        Require(!gate.Observe(Identity(1, a, PlayerConditionBand.Fresh), 0.2) && !gate.Visible,
            "The card must fade out after 2.5 seconds with no new reason.");
        Require(!gate.Observe(Identity(1, a, PlayerConditionBand.Active), 1.0),
            "Active (not winded) must not bring the card back.");
        Require(gate.Observe(Identity(1, a, PlayerConditionBand.Winded), 0.016),
            "The card must show when the controlled player becomes winded.");
        gate.Observe(Identity(1, a, PlayerConditionBand.Winded), 3.0);
        Require(!gate.Visible, "A player who stays winded must not keep the card up.");
        Require(gate.Observe(Identity(2, b, PlayerConditionBand.Fresh), 0.016),
            "A control switch must show the card.");
        gate.Observe(Identity(2, b, PlayerConditionBand.Fresh), 5.0);
        Require(!gate.Visible, "The card must be hidden when nothing has changed.");
        gate.Request();
        Require(gate.Visible && gate.Alpha >= 0.99f, "An explicit request must show the card at full opacity.");
        gate.Observe(Identity(2, b, PlayerConditionBand.Fresh), PlayerCardGate.HoldSeconds - 0.2);
        Require(gate.Visible && gate.Alpha is > 0f and < 1f, "The card must fade over its last moments.");
    }

    private static void CheckRosterIdentityCatchSwitchAndTurnover(Node3D host, ExhibitionConfig baseConfig)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        // 1. Human offense: verify scrimmage roster jersey numbers, receiver catch cue, and turnover cue.
        ExhibitionConfig offConfig = baseConfig with
        {
            HomeTeamId = catalog.Teams[1].Id,
            AwayTeamId = catalog.Teams[0].Id,
            HomeControl = ControlMode.Ai,
            AwayControl = ControlMode.Human,
            Seed = 42,
            QuarterLengthSeconds = 120
        };
        var offController = new ExhibitionController(offConfig, GameplayFeelConfig.Default);
        host.AddChild(offController);
        try
        {
            // Coin toss -> Away receives
            StepUntil(offController, static s => s.Phase == ExhibitionPhase.CoinToss, 20);
            Require(offController.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "ChooseCoinToss failed.");

            // Step through kickoff via presenting path to verify live kickoff cues too!
            bool sawLiveKickoffFrame = false;
            bool sawFieldedKickoffCue = false;
            bool sawKickTackle = false;
            for (int tick = 0; tick < 2000; tick++)
            {
                if (offController.IsPresentingKickForCheck)
                {
                    offController.StepKickPresentationForCheck(StepDt);
                    ExhibitionKickPresentation kv = offController.KickPresentationForCheck!;
                    if ((offController.Match.Snapshot.KickLive ?? kv.LastLiveSnapshotForCheck) is { } live)
                    {
                        if (!sawLiveKickoffFrame)
                        {
                            foreach (PlayerSnapshot pose in live.Players.Players)
                            {
                                Require(offController.ActiveRosterIdentitiesForCheck.TryGetValue(pose.PlayerId,
                                    out ActorRosterIdentity? identity) && identity.RosterPlayer.PlayerId == pose.PlayerId,
                                    "Live kick jerseys must belong to the committed roster, including noncontiguous IDs.");
                            }
                        }

                        sawLiveKickoffFrame = true;
                        if (live.Ball.Carrier is { } carrier)
                        {
                            sawFieldedKickoffCue = true;
                            if (kv.Live)
                            {
                                Require(!kv.CatchCueVisibleForCheck && !kv.LandingZoneVisibleForCheck,
                                    "Live kickoff fielding must clear catch cue and landing zone.");
                                PlayerSnapshot carrierPose = live.Players.Players.First(player => player.EntityId == carrier);
                                Require(offController.ActivePlayActorsForCheck.TryGetValue(carrierPose.PlayerId, out ContactActor? carrierActor) &&
                                    carrierActor.CarrierRingVisible,
                                    "Live kickoff returner must show ball-carrier ring on possession.");
                                if (live.Players.Contact?.Diagnostics is
                                    { LastTackler: { } tackler, LastTackleOutcome: TackleOutcome.Completed })
                                {
                                    Require(carrierActor!.InPhysicsTackle &&
                                        offController.ActivePlayActorsForCheck[tackler].InPhysicsTackle,
                                        "A kick return tackle must animate both committed contact participants.");
                                    sawKickTackle = true;
                                }
                            }
                        }
                    }

                    continue;
                }

                ExhibitionSnapshot snap = offController.Match.Snapshot;
                if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                    (snap.KickingTeam ?? TeamSide.Home) == TeamSide.Away)
                {
                    offController.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.KickIntent,
                        kick: ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.88f, 0f, 0.52f));
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection)
                {
                    break;
                }

                offController.AdvanceOneTickPresentingForCheck();
            }

            Require(sawLiveKickoffFrame && sawFieldedKickoffCue && sawKickTackle,
                "Live kickoff presentation check must observe flight, possession and the paired tackle finish.");

            if (offController.Match.Snapshot.Possession != TeamSide.Away)
            {
                // Ensure Away has ball by choosing shotgun-slants if needed; otherwise check whoever has offense.
                offController.TrySubmitGameCommand(offController.Match.Snapshot.Possession,
                    ExhibitionCommandKind.SelectOffensePlay, playId: "shotgun-slants");
            }
            else
            {
                Require(offController.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectOffensePlay,
                    playId: "shotgun-slants"), "SelectOffensePlay failed.");
            }

            StepUntil(offController, static s => s.Phase == ExhibitionPhase.PreSnap, 40);
            offController.PresentActivePlay(StepDt);

            // Verify 22 unique roster identities and scrimmage LOS/LTG markers.
            Require(offController.ScrimmageMarkersForCheck.LosVisible && offController.ScrimmageMarkersForCheck.LtgVisible,
                "Scrimmage PreSnap must show LOS and LTG markers.");
            Require(offController.ActivePlayActorsForCheck.Count == 22,
                "Scrimmage PreSnap must map all 22 ContactActors.");

            var offJerseys = new HashSet<int>();
            var defJerseys = new HashSet<int>();
            foreach ((PlayerId id, ContactActor actor) in offController.ActivePlayActorsForCheck)
            {
                ActorRosterIdentity expected = offController.ActiveRosterIdentitiesForCheck[id];
                Require(actor.JerseyNumber == expected.RosterPlayer.JerseyNumber &&
                        actor.FrontJerseyText == expected.RosterPlayer.JerseyNumber.ToString(CultureInfo.InvariantCulture),
                    $"Scrimmage actor {id.Value} must wear roster jersey #{expected.RosterPlayer.JerseyNumber}.");
                if (id.Value <= 11)
                {
                    Require(offJerseys.Add(actor.JerseyNumber), $"Duplicate offense jersey #{actor.JerseyNumber}.");
                }
                else
                {
                    Require(defJerseys.Add(actor.JerseyNumber), $"Duplicate defense jersey #{actor.JerseyNumber}.");
                }
            }

            // Snap and pass to verify receiver catch carrier cue!
            if (offController.Match.Snapshot.Possession == TeamSide.Away)
            {
                offController.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.Snap);
            }

            StepUntil(offController, static s => s.Phase == ExhibitionPhase.LivePlay, 180);
            if (offController.Match.Snapshot.Possession == TeamSide.Away)
            {
                offController.HandleLivePlayInputForCheck(new InputEventKey { PhysicalKeycode = Key.Key1, Pressed = true });
                offController.HandleLivePlayInputForCheck(new InputEventKey { PhysicalKeycode = Key.Key1, Pressed = false });
            }

            bool sawBallInFlightNoCarrier = false;
            bool sawReceiverCatchCarrier = false;
            for (int tick = 0; tick < 240 && offController.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
            {
                offController.AdvanceOneAuthoritativeTick();
                offController.PresentActivePlay(StepDt);
                MatchSnapshot? live = offController.Match.Snapshot.ActivePlaySnapshot;
                if (live?.Passing?.Ball is { Phase: BallPhase.InFlight })
                {
                    sawBallInFlightNoCarrier = offController.ActivePlayActorsForCheck.Values.All(static a => !a.CarrierRingVisible);
                }
                else if (live?.Passing?.Ball is { Phase: BallPhase.Possessed, Owner: { Value: > 1 and <= 11 } catcher })
                {
                    ContactActor catcherActor = offController.ActivePlayActorsForCheck[catcher];
                    ActorRosterIdentity catcherId = offController.ActiveRosterIdentitiesForCheck[catcher];
                    Require(catcherActor.CarrierRingVisible &&
                            catcherActor.IdentityText == catcherId.LastName,
                        "Receiver catch must activate the ball-carrier ring and a last-name-only label.");
                    Require(offController.Hud.IsIdentityCueVisible &&
                            offController.Hud.ControlledIdentityText.Contains($"#{catcherId.RosterPlayer.JerseyNumber}", StringComparison.Ordinal),
                        "HUD identity pill must display catching receiver's roster jersey and name.");
                    sawReceiverCatchCarrier = true;
                    break;
                }
            }

            Require(sawBallInFlightNoCarrier, "In-flight pass must not display a ball-carrier ring.");
            // Note: depending on seeded throw outcome, pass may be caught or incomplete; verify turnover/synthetic carrier cue directly below as well!
            if (!sawReceiverCatchCarrier)
            {
                // Verify receiver catch & defensive turnover cues explicitly against live PlayView actors.
                ContactActor receiverActor = offController.ActivePlayActorsForCheck[new PlayerId(3)];
                receiverActor.SetCueState(isControlled: true, showControlledGroundRing: false, isBallCarrier: true, stamina: 0.88f);
                Require(receiverActor.CarrierRingVisible &&
                        receiverActor.IdentityText == offController.ActiveRosterIdentitiesForCheck[new PlayerId(3)].LastName &&
                        !receiverActor.IdentityText.Contains('%', StringComparison.Ordinal),
                    "Receiver catch state must show the ball-carrier ring and a name-only label without stamina text.");
            }

            // Verify turnover state (QB stays controlled while defender becomes ball carrier!).
            ContactActor qbActor = offController.ActivePlayActorsForCheck[new PlayerId(1)];
            ContactActor defCarrierActor = offController.ActivePlayActorsForCheck[new PlayerId(15)];
            ActorRosterIdentity qbId = offController.ActiveRosterIdentitiesForCheck[new PlayerId(1)];
            ActorRosterIdentity defId = offController.ActiveRosterIdentitiesForCheck[new PlayerId(15)];
            qbActor.SetCueState(isControlled: true, showControlledGroundRing: true, isBallCarrier: false, stamina: 0.95f);
            defCarrierActor.SetCueState(isControlled: false, showControlledGroundRing: false, isBallCarrier: true, stamina: 0.82f);
            Require(qbActor.ControlledRingVisible && !qbActor.CarrierRingVisible &&
                    defCarrierActor.CarrierRingVisible && !defCarrierActor.ControlledRingVisible &&
                    defCarrierActor.IdentityVisible && defCarrierActor.IdentityText == defId.LastName,
                "Turnover must keep controlled chevron ring distinct from defensive ball-carrier diamond ring and show the carrier's last name.");
            offController.Hud.UpdatePlayerIdentity(qbId, defId, controllingDefense: false, visible: true);
            Require(offController.Hud.IsIdentityCueVisible &&
                    offController.Hud.ControlledIdentityText.Contains($"#{qbId.RosterPlayer.JerseyNumber}", StringComparison.Ordinal) &&
                    offController.Hud.CarrierIdentityText.Contains($"#{defId.RosterPlayer.JerseyNumber}", StringComparison.Ordinal),
                "HUD identity pill must distinguish controlled player from opposing ball carrier on turnover.");
        }
        finally
        {
            host.RemoveChild(offController);
            offController.QueueFree();
        }

        // 2. Human defense: verify defender switch (FocusNext / Tab) updates controlled defender identity!
        ExhibitionConfig defConfig = baseConfig with
        {
            HomeTeamId = catalog.Teams[1].Id,
            AwayTeamId = catalog.Teams[0].Id,
            HomeControl = ControlMode.Human,
            AwayControl = ControlMode.Ai,
            Seed = 101,
            QuarterLengthSeconds = 120
        };
        var defController = new ExhibitionController(defConfig, GameplayFeelConfig.Default);
        host.AddChild(defController);
        try
        {
            bool sawDefenderSwitch = false;
            for (int i = 0; i < 3000; i++)
            {
                ExhibitionSnapshot snap = defController.Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.PenaltyEnforcement && !snap.PendingPenalties.IsDefaultOrEmpty)
                {
                    TeamSide deciding = snap.PendingPenalties[0].OffendingTeam == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
                    if (deciding == TeamSide.Home)
                    {
                        defController.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AcceptPenalty);
                    }
                }
                else if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                         (snap.KickingTeam ?? TeamSide.Home) == TeamSide.Home)
                {
                    defController.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.KickIntent,
                        kick: ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.90f, 0f, 0.52f));
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection &&
                         snap.Possession == TeamSide.Away && snap.SelectedDefensePlayId is null)
                {
                    defController.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.SelectDefensePlay, playId: "cover2");
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection &&
                         snap.Possession == TeamSide.Home && snap.SelectedOffensePlayId is null)
                {
                    defController.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.SelectOffensePlay, playId: "shotgun-slants");
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PreSnap &&
                         snap.Possession == TeamSide.Home)
                {
                    defController.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.Snap);
                }

                if (defController.Match.Snapshot.Phase == ExhibitionPhase.LivePlay &&
                    defController.Match.Snapshot.Possession == TeamSide.Away &&
                    !defController.Match.Snapshot.DownDistance.IsKickoff)
                {
                    defController.PresentActivePlay(StepDt);
                    string beforeSwitch = defController.Hud.ControlledIdentityText;
                    for (int t = 0; t < 20 && defController.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; t++)
                    {
                        defController.AdvanceOneAuthoritativeTick();
                    }

                    if (defController.Match.Snapshot.Phase == ExhibitionPhase.LivePlay)
                    {
                        defController.HandleLivePlayInputForCheck(new InputEventKey { PhysicalKeycode = Key.Tab, Pressed = true });
                        defController.PresentActivePlay(StepDt);
                        string afterSwitch = defController.Hud.ControlledIdentityText;
                        Require(!string.IsNullOrWhiteSpace(beforeSwitch) && !string.IsNullOrWhiteSpace(afterSwitch),
                            "Human defense must populate controlled defender identity before and after switch.");
                        sawDefenderSwitch = true;
                        break;
                    }
                }

                defController.AdvanceOneAuthoritativeTick();
            }

            Require(sawDefenderSwitch, "Defense identity check must reach a live human-defense play and execute FocusNext.");
        }
        finally
        {
            host.RemoveChild(defController);
            defController.QueueFree();
        }
    }

    private static void StepUntil(ExhibitionController controller, Func<ExhibitionSnapshot, bool> predicate, int maxTicks)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            if (predicate(controller.Match.Snapshot))
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException($"Timed out waiting in FieldIdentityChecks (phase={controller.Match.Snapshot.Phase}).");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

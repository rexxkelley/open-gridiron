// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Headless Godot verification routine for M7 Stream D stadium tickets (GF-24, GF-18, GF-20, GF-17),
/// invoked as part of <c>--exhibition-check</c>.
/// </summary>
internal static class StadiumChecks
{
    private const float BowlHalfLength = 70f;
    private const float AwaySectionStartFraction = 0.55f;

    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        Require(catalog.Count >= 2, $"Expected at least 2 default teams, found {catalog.Count}.");

        // Use teams with distinct primary hues so crowd-shirt color distribution can be measured directly.
        TeamDefinition homeTeam = catalog.Teams[1]; // Cascadia Timber (#1f5c3a)
        TeamDefinition awayTeam = catalog.Teams[0]; // Harbor Sentinels (#0f3460)

        VerifyEnvironmentAndLightingIsolation(host, homeTeam, awayTeam);
        VerifyHomeCrowdWeightingAndShaders(host, homeTeam, awayTeam);
        VerifyEventDrivenRibbonBoardsAndSignWaves(host, homeTeam, awayTeam);
        CheckOfficials(host, homeTeam, awayTeam);

        GD.Print("OPENGRIDIRON_STADIUM_CHECKS_OK");
    }

    private static void VerifyEnvironmentAndLightingIsolation(Node3D host, TeamDefinition homeTeam,
        TeamDefinition awayTeam)
    {
        var aiConfig = new ExhibitionConfig(
            HomeTeamId: homeTeam.Id,
            AwayTeamId: awayTeam.Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 42,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: true);

        var controller = new ExhibitionController(aiConfig, GameplayFeelConfig.Default);
        host.AddChild(controller);

        MatchSnapshot? samplePlaySnap = null;
        bool sawCoinToss = false;
        bool sawPreSnap = false;
        bool sawLivePlay = false;

        try
        {
            for (int tick = 0; tick < 3600; tick++)
            {
                controller.AdvanceOneAuthoritativeTick();
                ExhibitionSnapshot snap = controller.Match.Snapshot;

                if (snap.Phase == ExhibitionPhase.CoinToss)
                {
                    sawCoinToss = true;
                    AssertSingleBroadcastSetup(controller, "CoinToss");
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PreSnap &&
                    snap.ActivePlaySnapshot is not null)
                {
                    sawPreSnap = true;
                    samplePlaySnap ??= snap.ActivePlaySnapshot;
                    AssertSingleBroadcastSetup(controller, "PreSnap");
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.LivePlay &&
                    snap.ActivePlaySnapshot is not null)
                {
                    sawLivePlay = true;
                    AssertSingleBroadcastSetup(controller, "LivePlay");
                    break;
                }
            }

            Require(sawCoinToss, "Stadium environment check must step through CoinToss.");
            Require(sawPreSnap && samplePlaySnap is not null,
                "Stadium environment check must step into scrimmage PreSnap with ContactView mounted.");
            Require(sawLivePlay,
                "Stadium environment check must step into scrimmage LivePlay with ContactView mounted.");
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }

        // Practice mode isolation: a standalone ContactView without an exhibition parent must keep its own
        // linear WorldEnvironment and DirectionalLight3D unchanged.
        var practiceScene = new Node3D { Name = "StandalonePracticeEnvironmentCheck" };
        host.AddChild(practiceScene);
        try
        {
            Require(!StadiumPresentation.HasBroadcastEnvironment(practiceScene),
                "Standalone practice scene must not report a broadcast environment.");
            Require(!StadiumPresentation.HasBroadcastFloodlights(practiceScene),
                "Standalone practice scene must not report broadcast floodlights.");

            _ = new ContactView(
                practiceScene,
                samplePlaySnap!,
                SimulationConfiguration.Default,
                new ContactOptions(),
                ContactDebug.Off,
                [],
                new Color(homeTeam.PrimaryColorHex),
                new Color(awayTeam.PrimaryColorHex),
                manageHud: false,
                allowRig: false);

            var practiceEnvs = practiceScene.FindChildren("*", "WorldEnvironment", recursive: true, owned: false)
                .OfType<WorldEnvironment>()
                .ToList();
            Require(practiceEnvs.Count == 1,
                $"Standalone ContactView must create 1 plain WorldEnvironment, found {practiceEnvs.Count}.");
            Require(practiceEnvs[0].Environment.TonemapMode == Godot.Environment.ToneMapper.Linear,
                "Standalone ContactView environment must remain Linear so practice mode visuals stay unchanged.");
            Require(!practiceEnvs[0].Environment.SsaoEnabled && !practiceEnvs[0].Environment.SsilEnabled &&
                    !practiceEnvs[0].Environment.GlowEnabled && !practiceEnvs[0].Environment.AdjustmentEnabled,
                "Standalone ContactView environment must keep post-processing disabled.");

            var practiceLights = practiceScene.FindChildren("*", "DirectionalLight3D", recursive: true, owned: false)
                .OfType<DirectionalLight3D>()
                .ToList();
            Require(practiceLights.Count == 1,
                $"Standalone ContactView must create 1 DirectionalLight3D, found {practiceLights.Count}.");
        }
        finally
        {
            host.RemoveChild(practiceScene);
            practiceScene.QueueFree();
        }

        GD.Print("OPENGRIDIRON_STADIUM_ENV_CHECK_OK world_envs=1 floodlights=4 practice_preserved=true");
    }

    private static void AssertSingleBroadcastSetup(Node controller, string phaseLabel)
    {
        var envs = controller.FindChildren("*", "WorldEnvironment", recursive: true, owned: false)
            .OfType<WorldEnvironment>()
            .ToList();
        Require(envs.Count == 1,
            $"Exhibition scene during {phaseLabel} must contain exactly 1 WorldEnvironment, found {envs.Count}.");
        WorldEnvironment env = envs[0];
        Require(env.Name == "ExhibitionEnvironment",
            $"Authoritative exhibition WorldEnvironment must be ExhibitionEnvironment during {phaseLabel}, found {env.Name}.");
        Require(env.Environment.TonemapMode == Godot.Environment.ToneMapper.Agx,
            $"ExhibitionEnvironment must keep Agx tonemapping during {phaseLabel}.");
        Require(env.Environment.SsaoEnabled && env.Environment.SsilEnabled &&
                env.Environment.GlowEnabled && env.Environment.AdjustmentEnabled,
            $"ExhibitionEnvironment must keep SSAO, SSIL, glow and color adjustment enabled during {phaseLabel}.");
        Require(env.GetNodeOrNull<CanvasLayer>(StadiumPresentation.VignetteName) is not null,
            $"ExhibitionEnvironment must include {StadiumPresentation.VignetteName} during {phaseLabel}.");

        var lights = controller.FindChildren("*", "DirectionalLight3D", recursive: true, owned: false)
            .OfType<DirectionalLight3D>()
            .ToList();
        Require(lights.Count == 4,
            $"Exhibition scene during {phaseLabel} must contain exactly 4 stadium DirectionalLight3D floodlights, found {lights.Count}.");
        int shadowed = lights.Count(static light => light.ShadowEnabled);
        Require(shadowed == 1,
            $"Exhibition scene during {phaseLabel} must have exactly 1 shadowed key floodlight (no duplicate ContactView shadow light), found {shadowed}.");
    }

    private static void VerifyHomeCrowdWeightingAndShaders(Node3D host, TeamDefinition homeTeam,
        TeamDefinition awayTeam)
    {
        var homeColor = new Color(homeTeam.PrimaryColorHex);
        var awayColor = new Color(awayTeam.PrimaryColorHex);
        var homeTrim = new Color(homeTeam.SecondaryColorHex);
        var awayTrim = new Color(awayTeam.SecondaryColorHex);

        Node3D stadium = StadiumPresentation.CreateStadium(homeColor, awayColor);
        host.AddChild(stadium);
        try
        {
            int wideTotal = 0;
            int wideHome = 0;
            int wideHomeAllegiance = 0;
            int bowlTotal = 0;
            int bowlHome = 0;
            int awayZoneTotal = 0;
            int awayZoneAway = 0;

            (StadiumPresentation.CrowdTierData lowerTier, StadiumPresentation.CrowdTierData upperTier) =
                StadiumPresentation.BuildCrowdTiersForCheck(homeColor, awayColor);

            float wideBoundaryX = BowlHalfLength * AwaySectionStartFraction;
            foreach ((string name, StadiumPresentation.CrowdTierData tier) in new[]
            {
                ("LowerBowlCrowd", lowerTier),
                ("UpperBowlCrowd", upperTier)
            })
            {
                MultiMeshInstance3D? node = stadium.GetNodeOrNull<MultiMeshInstance3D>(name);
                Require(node?.Multimesh is not null, $"Stadium must include {name} MultiMeshInstance3D.");
                MultiMesh mesh = node!.Multimesh!;
                Require(mesh.InstanceCount > 1000 && mesh.InstanceCount == tier.Transforms.Count,
                    $"{name} must instance crowd fans matching built tier count ({tier.Transforms.Count}), found {mesh.InstanceCount}.");

                for (int i = 0; i < tier.Transforms.Count; i++)
                {
                    Vector3 origin = tier.Transforms[i].Origin;
                    Color shirt = tier.Shirts[i];
                    bool isHomeShirt = MatchesScaledHue(shirt, homeColor);
                    bool isAwayShirt = MatchesScaledHue(shirt, awayColor);
                    bool hasHomeAllegiance = shirt.A >= 0.5f;

                    bowlTotal++;
                    if (isHomeShirt)
                    {
                        bowlHome++;
                    }

                    if (MathF.Abs(origin.X) <= wideBoundaryX)
                    {
                        wideTotal++;
                        if (isHomeShirt)
                        {
                            wideHome++;
                        }

                        if (hasHomeAllegiance)
                        {
                            wideHomeAllegiance++;
                        }
                    }

                    if (origin.X > wideBoundaryX)
                    {
                        awayZoneTotal++;
                        if (isAwayShirt)
                        {
                            awayZoneAway++;
                        }
                    }
                }
            }

            float wideHomeShare = (float)wideHome / wideTotal;
            float wideHomeAllegianceShare = (float)wideHomeAllegiance / wideTotal;
            float bowlHomeShare = (float)bowlHome / bowlTotal;
            float awayEndZoneShare = (float)awayZoneAway / awayZoneTotal;

            Require(wideHomeShare >= 0.65f,
                $"Wide-shot sideline crowd must be >= 65% home shirt color, found {wideHomeShare:P1}.");
            Require(wideHomeAllegianceShare >= 0.85f,
                $"Wide-shot sideline crowd allegiance must lean strongly home, found {wideHomeAllegianceShare:P1}.");
            Require(bowlHomeShare >= 0.65f,
                $"Full-bowl home shirt color share must be >= 65%, found {bowlHomeShare:P1}.");
            Require(awayEndZoneShare >= 0.20f,
                $"Away end-zone pocket must preserve visible away fans (>= 20%), found {awayEndZoneShare:P1}.");

            StadiumPresentation.SetCrowdTrimColors(stadium, homeTrim, awayTrim);
            StadiumPresentation.CheerCrowd(stadium, home: 0.85f, away: 0f, homeSign: 1f, awaySign: 0f);
            foreach (string name in new[] { "LowerBowlCrowd", "UpperBowlCrowd" })
            {
                var mat = stadium.GetNodeOrNull<MultiMeshInstance3D>(name)?.Multimesh?.Mesh?.SurfaceGetMaterial(0)
                    as ShaderMaterial;
                Require(mat is not null, $"{name} must use ShaderMaterial.");
                Require(MathF.Abs((float)mat!.GetShaderParameter("home_cheer") - 0.85f) < 0.001f,
                    $"{name} must update home_cheer shader parameter.");
                Require(MathF.Abs((float)mat.GetShaderParameter("home_sign") - 1f) < 0.001f,
                    $"{name} must update home_sign shader parameter.");
                Require(MathF.Abs((float)mat.GetShaderParameter("away_sign")) < 0.001f,
                    $"{name} must keep away_sign at 0 during home score.");
                Require(ColorDistance((Color)mat.GetShaderParameter("home_trim"), homeTrim) < 0.01f,
                    $"{name} must apply home_trim color.");
                Require(ColorDistance((Color)mat.GetShaderParameter("away_trim"), awayTrim) < 0.01f,
                    $"{name} must apply away_trim color.");
            }

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_CROWD_WEIGHTING_OK wide_home={wideHomeShare:F3} bowl_home={bowlHomeShare:F3} away_pocket={awayEndZoneShare:F3}"));
        }
        finally
        {
            host.RemoveChild(stadium);
            stadium.QueueFree();
        }
    }

    private static void VerifyEventDrivenRibbonBoardsAndSignWaves(Node3D host, TeamDefinition homeTeam,
        TeamDefinition awayTeam)
    {
        var aiConfig = new ExhibitionConfig(
            HomeTeamId: homeTeam.Id,
            AwayTeamId: awayTeam.Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 42,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: true);

        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(aiConfig);
        Node3D stadium = StadiumPresentation.CreateStadium(new Color(homeTeam.PrimaryColorHex),
            new Color(awayTeam.PrimaryColorHex));
        var boards = new VideoBoards(bundle.Match, bundle.HomeTeam, bundle.AwayTeam, stadium);
        host.AddChild(stadium);
        host.AddChild(boards);

        try
        {
            ShaderMaterial? ribbonMat = stadium.GetNodeOrNull<MeshInstance3D>("LedRibbon")?.Mesh?.SurfaceGetMaterial(0)
                as ShaderMaterial;
            ShaderMaterial? wallMat = stadium.GetNodeOrNull<MeshInstance3D>("WallPads")?.Mesh?.SurfaceGetMaterial(0)
                as ShaderMaterial;
            Require(ribbonMat is not null && wallMat is not null,
                "Stadium must expose LedRibbon and WallPads ShaderMaterials.");
            Require(ribbonMat!.GetShaderParameter("message_tex").VariantType == Variant.Type.Object,
                "VideoBoards._Ready must bind its SubViewport texture onto LedRibbon.");

            boards.SyncForCheck();
            foreach (string score in new[] { "7", "28", "105" })
            {
                int size = VideoBoards.FitScoreFontSize(score);
                float width = UiTheme.Display.GetStringSize(score, HorizontalAlignment.Left, -1, size).X;
                Require(width <= 222f && size >= 64,
                    $"Video board score '{score}' must fit its 222 px box; font {size} measures {width:0} px.");
            }

            var seenRibbons = new HashSet<string>(StringComparer.Ordinal);
            bool sawSignFlash = false;
            bool sawThirdDownDefense = false;
            bool sawRibbonInactiveAtIdle = false;
            int lastEventCount = bundle.Match.Events.Count;
            ExhibitionPhase lastPhase = bundle.Match.Snapshot.Phase;
            int lastDown = bundle.Match.Snapshot.DownDistance.Down;

            const int maxTicks = 45_000;
            for (int tick = 0; tick < maxTicks && bundle.Match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
            {
                bundle.Match.AdvanceOneTick();
                ExhibitionSnapshot snap = bundle.Match.Snapshot;
                bool changed = bundle.Match.Events.Count != lastEventCount || snap.Phase != lastPhase ||
                    snap.DownDistance.Down != lastDown || tick % 30 == 0;
                if (!changed)
                {
                    continue;
                }

                lastEventCount = bundle.Match.Events.Count;
                lastPhase = snap.Phase;
                lastDown = snap.DownDistance.Down;

                boards.SyncForCheck(30.0 / ExhibitionMatch.TickRateHz);
                if (boards.RibbonActiveForCheck)
                {
                    seenRibbons.Add(boards.RibbonMessageForCheck);
                    if (boards.RibbonMessageForCheck == "DEFENSE")
                    {
                        Require(snap.Possession == TeamSide.Away && snap.DownDistance.Down == 3 &&
                                !snap.DownDistance.IsKickoff && !snap.DownDistance.IsTryAttempt,
                            "Situational DEFENSE ribbon must only display on 3rd-down home defense.");
                        sawThirdDownDefense = true;
                    }
                }
                else
                {
                    sawRibbonInactiveAtIdle = true;
                }

                if (boards.HomeSignForCheck > 0f || boards.AwaySignForCheck > 0f)
                {
                    sawSignFlash = true;
                }
            }

            Require(bundle.Match.Snapshot.Phase == ExhibitionPhase.Final,
                "Seeded match in stadium check must finish at Final.");
            // A score on the last play has the ribbon first; FINAL follows it.
            boards.SyncForCheck(10.0);
            if (boards.RibbonActiveForCheck)
            {
                seenRibbons.Add(boards.RibbonMessageForCheck);
            }

            Require(seenRibbons.Contains("FIRST DOWN"),
                $"Event-driven ribbon must display FIRST DOWN during real match (saw: {string.Join(", ", seenRibbons)}).");
            Require(seenRibbons.Contains("FINAL") &&
                    (seenRibbons.Contains("TOUCHDOWN") || seenRibbons.Contains("FIELD GOAL")),
                $"Event-driven ribbon must display scoring play and FINAL (saw: {string.Join(", ", seenRibbons)}).");
            Require(sawSignFlash,
                "Scoring plays during the seeded match must trigger the crowd rally-card sign wave.");
            Require(sawThirdDownDefense,
                "Situational ribbon must display DEFENSE when home is on 3rd-down defense.");
            Require(sawRibbonInactiveAtIdle,
                "Ribbon must fall back to idle chevron graphics outside active event windows.");

            // Explicit celebration + sign-wave decay + idle return + rematch check.
            boards.Celebrate(TeamSide.Home, "TOUCHDOWN");
            Require(boards.RibbonActiveForCheck && boards.RibbonMessageForCheck == "TOUCHDOWN" &&
                    boards.RibbonTeamForCheck == TeamSide.Home,
                "Celebrate(Home, TOUCHDOWN) must immediately activate the TOUCHDOWN ribbon.");
            Require(boards.HomeCheerForCheck == 1f && boards.HomeSignForCheck == 1f,
                "Score celebration must drive home crowd cheer and rally-card sign wave immediately.");
            Require((float)ribbonMat.GetShaderParameter("message_active") > 0.5f &&
                    (float)wallMat!.GetShaderParameter("event_mix") > 0.25f,
                "Active TOUCHDOWN event must enable LedRibbon message mode and pulse WallPads.");

            // Optional controller hook for QB sacks (without touching ExhibitionController.cs in Lane D).
            long seq = 1;
            Require(bundle.Match.Submit(TeamSide.Home, new ExhibitionCommand(
                1, bundle.Match.Snapshot.MatchId, seq++, new SimulationTick(bundle.Match.Snapshot.GameTick.Value + 1),
                TeamSide.Home, ExhibitionCommandKind.Rematch)), "Rematch must be admitted on Final match.");
            bundle.Match.AdvanceOneTick();
            boards.SyncForCheck();
            Require(!boards.RibbonActiveForCheck && boards.HomeSignForCheck == 0f && boards.HomeCheerForCheck == 0f,
                "Rematch must clear active score celebration ribbons and crowd sign waves.");

            boards.Celebrate(TeamSide.Away, "FIELD GOAL");
            Require(boards.RibbonMessageForCheck == "FIELD GOAL" && boards.AwaySignForCheck == 1f,
                "Away FIELD GOAL must trigger away sign wave and ribbon message.");
            boards.SyncForCheck(5.0);
            Require(boards.AwaySignForCheck == 0f && boards.RibbonActiveForCheck,
                "Brief rally-card sign flash must fade within ~4s while ribbon finish holds.");
            boards.SyncForCheck(5.0);
            Require(!boards.RibbonActiveForCheck && (float)ribbonMat.GetShaderParameter("message_active") < 0.5f &&
                    (float)wallMat!.GetShaderParameter("event_mix") < 0.01f,
                "Expired event ribbon must return LedRibbon and WallPads to idle chevron graphics.");

            TeamSide expectedDefender = bundle.Match.Snapshot.Possession == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            boards.OnResultCue(new ExhibitionResultCue(
                bundle.Match.Snapshot.MatchId.Value,
                bundle.Match.Snapshot.PlayNumber,
                IsPlayResult: true,
                ResultCueCategory.Sack,
                Title: "SACK",
                Detail: "-7 YDS",
                AccentColor: Colors.Gold,
                DurationSeconds: 2.0,
                HoldSeconds: 1.0));
            Require(boards.RibbonActiveForCheck && boards.RibbonMessageForCheck == "SACK" &&
                    boards.RibbonTeamForCheck == expectedDefender,
                "OnResultCue(Sack) hook must drive SACK ribbon for the defending team.");
            boards.OnResultCue(new ExhibitionResultCue(
                bundle.Match.Snapshot.MatchId.Value,
                bundle.Match.Snapshot.PlayNumber,
                IsPlayResult: true,
                ResultCueCategory.FirstDown,
                Title: "FIRST DOWN",
                Detail: "",
                AccentColor: Colors.Gold,
                DurationSeconds: 1.2,
                HoldSeconds: 0.5));
            Require(boards.RibbonMessageForCheck == "SACK",
                "OnResultCue must ignore FirstDown so ExhibitionMatch.Events remains the single driver.");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_RIBBON_BOARD_OK events={string.Join("|", seenRibbons.OrderBy(static s => s, StringComparer.Ordinal))} saw_match_sign_flash={sawSignFlash}"));
        }
        finally
        {
            host.RemoveChild(boards);
            boards.QueueFree();
            host.RemoveChild(stadium);
            stadium.QueueFree();
        }
    }

    internal static void RunOfficials(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        CheckOfficials(host, catalog.Teams[1], catalog.Teams[0]);
        CheckPenaltyFlag(host, catalog.Teams[1], catalog.Teams[0]);
    }

    /// <summary>
    /// Deterministic penalty-flag check: a pending flag makes the nearest official throw it, it lands on the turf at
    /// the foul spot with that official giving the penalty signal, and it leaves the field once the penalty clears.
    /// </summary>
    private static void CheckPenaltyFlag(Node3D host, TeamDefinition homeTeam, TeamDefinition awayTeam)
    {
        var config = new ExhibitionConfig(
            HomeTeamId: homeTeam.Id,
            AwayTeamId: awayTeam.Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 42,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: true);

        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        var officials = new Officials();
        host.AddChild(officials);

        try
        {
            ExhibitionSnapshot clean = bundle.Match.Snapshot;
            const double frame = 1.0 / 60.0;
            officials.Sync(clean, null, frame);
            Require(!officials.ThrownFlagVisible, "No penalty flag may show before a penalty is pending.");

            const float spotX = 10.0f;
            var flag = new PenaltyFlag(default, PenaltyKind.OffensiveHolding, TeamSide.Home, null, 10f, false, false,
                false, PenaltyEnforcementSpot.SpotOfFoul, spotX, "Holding");
            ExhibitionSnapshot flagged = clean with
            {
                Phase = ExhibitionPhase.PenaltyEnforcement,
                PendingPenalties = ImmutableArray.Create(flag)
            };

            officials.Sync(flagged, null, frame);
            Require(officials.ThrownFlagVisible, "A flagged play must throw the penalty flag.");
            OfficialRole thrower = officials.FlagThrowerRole ?? throw new InvalidOperationException("The flag needs a thrower.");
            Require(officials.OfficialCurrentSignal(thrower) == OfficialSignal.Penalty,
                $"{thrower} must give the penalty signal during enforcement.");
            foreach (OfficialRole role in Enum.GetValues<OfficialRole>())
            {
                if (role != thrower)
                {
                    Require(officials.OfficialCurrentSignal(role) == OfficialSignal.None,
                        $"{role} must not give a signal on another official's flag.");
                }
            }

            for (int step = 0; step < 30; step++)
            {
                officials.Sync(flagged, null, frame);
            }

            Require(officials.ThrownFlagPosition.Y > 0.3f,
                $"The flag must be airborne mid-throw, got Y={officials.ThrownFlagPosition.Y:F3}.");

            for (int step = 0; step < 60; step++)
            {
                officials.Sync(flagged, null, frame);
            }

            Vector3 landed = officials.ThrownFlagPosition;
            Require(landed.Y >= 0f && landed.Y < 0.05f,
                $"The flag must land on the turf, got Y={landed.Y:F3}.");
            Require(MathF.Abs(landed.X - spotX) < 0.05f,
                $"The flag must land at the foul spot X={spotX:F2}, got X={landed.X:F2}.");
            (Vector3 _, Vector3 rightArm) = officials.OfficialArmRotationsDegrees(thrower);
            Require(rightArm.Z < -150f, $"The thrower's right arm must be raised for the signal, got {rightArm.Z:F1} deg.");

            officials.Sync(clean, null, frame);
            Require(!officials.ThrownFlagVisible, "The flag must leave the field once the penalty clears.");

            // A second penalty on a new spot/play must re-throw cleanly rather than reusing the prior landing.
            const float secondSpotX = -14.0f;
            var secondFlag = new PenaltyFlag(default, PenaltyKind.DefensivePassInterference, TeamSide.Away, null, 15f,
                true, false, false, PenaltyEnforcementSpot.SpotOfFoul, secondSpotX, "DPI");
            ExhibitionSnapshot secondFlagged = clean with
            {
                PlayNumber = clean.PlayNumber + 1,
                Phase = ExhibitionPhase.PenaltyEnforcement,
                PendingPenalties = ImmutableArray.Create(secondFlag)
            };
            officials.Sync(secondFlagged, null, frame);
            Require(officials.ThrownFlagVisible, "A subsequent penalty must throw a fresh flag.");
            for (int step = 0; step < 70; step++)
            {
                officials.Sync(secondFlagged, null, frame);
            }

            Vector3 secondLanded = officials.ThrownFlagPosition;
            Require(secondLanded.Y >= 0f && secondLanded.Y < 0.05f && MathF.Abs(secondLanded.X - secondSpotX) < 0.05f,
                $"The second penalty flag must land at X={secondSpotX:F2}, got ({secondLanded.X:F2}, {secondLanded.Y:F3}).");

            officials.Sync(clean, null, frame);
            Require(!officials.ThrownFlagVisible, "The second flag must also clear once resolved.");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_PENALTY_FLAG_OK thrower={thrower} landed_x={landed.X:F2} landed_y={landed.Y:F3}"));
        }
        finally
        {
            host.RemoveChild(officials);
            officials.QueueFree();
        }
    }

    private static void CheckOfficials(Node3D host, TeamDefinition homeTeam, TeamDefinition awayTeam)
    {
        var aiConfig = new ExhibitionConfig(
            HomeTeamId: homeTeam.Id,
            AwayTeamId: awayTeam.Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 42,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: true);

        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(aiConfig);
        using ExhibitionSessionBundle baseline = ExhibitionFactory.Create(aiConfig);

        var officials = new Officials();
        host.AddChild(officials);

        try
        {
            Require(officials.CrewCount == 5, $"Officials crew must contain 5 figures, found {officials.CrewCount}.");
            Require(!officials.UseCapsuleFallback, "Officials must start with skinned player models.");
            foreach (OfficialRole role in Enum.GetValues<OfficialRole>())
            {
                Require(!officials.OfficialUsesCapsule(role),
                    $"{role} must start with the player rig visible.");
            }

            const double dt = 1.0 / ExhibitionMatch.TickRateHz;
            var cameraRig = new PlayCameraRig();
            float sidelineY = (float)FieldDimensions.Reference.SidelineYMeters;
            float endLineX = (float)FieldDimensions.Reference.EndLineXMeters;

            bool sawPreSnap = false;
            bool sawLivePlay = false;
            bool sawDrift = false;
            float maxAnkleMotion = 0f;
            (Vector3 Left, Vector3 Right)? previousAnkles = null;
            float maxBallMoveX = 0f;
            Vector3 initialDownJudgePreSnap = Vector3.Zero;
            Vector3 initialLiveRef = Vector3.Zero;
            float minCameraClearance = float.PositiveInfinity;

            ExhibitionSnapshot? samplePreSnap = null;
            MatchSnapshot? samplePlaySnap = null;
            var observedRealSignals = new HashSet<OfficialSignal>();

            long liveSyncTicks = 0;
            int liveSyncCount = 0;
            const int maxTicks = 12_000;
            for (int tick = 0; tick < maxTicks && bundle.Match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
            {
                bundle.Match.AdvanceOneTick();
                baseline.Match.AdvanceOneTick();

                ExhibitionSnapshot snap = bundle.Match.Snapshot;
                ExhibitionSnapshot baseSnap = baseline.Match.Snapshot;
                Require(string.Equals(snap.StateHash, baseSnap.StateHash, StringComparison.Ordinal),
                    $"Officials must have zero effect on simulation hashes (mismatch at tick {tick}: {snap.StateHash} != {baseSnap.StateHash}).");

                long syncStart = Stopwatch.GetTimestamp();
                officials.Sync(snap, snap.ActivePlaySnapshot, dt);
                if (snap.Phase == ExhibitionPhase.LivePlay)
                {
                    liveSyncTicks += Stopwatch.GetTimestamp() - syncStart;
                    liveSyncCount++;
                }

                if (snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or
                    ExhibitionPhase.DeadBall or ExhibitionPhase.BetweenPlays)
                {
                    foreach (OfficialRole role in Enum.GetValues<OfficialRole>())
                    {
                        Vector3 pos = officials.OfficialPosition(role);
                        Require(IsFinite(pos), $"{role} position must stay finite (found {pos}).");
                        Require(MathF.Abs(pos.X) <= endLineX && MathF.Abs(pos.Z) <= sidelineY + 2.0f,
                            $"{role} must stay inside stadium field/sideline bounds (pos={pos}).");
                        Require(officials.OfficialIsVisible(role),
                            $"{role} must be visible during {snap.Phase}.");
                    }
                }

                if (officials.ActiveSignal != OfficialSignal.None)
                {
                    observedRealSignals.Add(officials.ActiveSignal);
                }

                if (snap.DownDistance.IsKickoff || snap.ActivePlaySnapshot is not { } playSnap)
                {
                    continue;
                }

                int attackSign = snap.DownDistance.AttackSign < 0 ? -1 : 1;
                float losX = FieldScrimmageMarkers.ComputeLayout(snap.DownDistance, snap.Phase).LosWorldX;
                Vector3 carrierOrBall = ResolveCarrierOrBallWorld(playSnap, losX);
                PlayCameraPose camPose = StepDefaultCamera(cameraRig, snap, playSnap, losX, attackSign, dt);

                if (snap.Phase == ExhibitionPhase.PreSnap)
                {
                    if (!sawPreSnap)
                    {
                        sawPreSnap = true;
                        samplePreSnap = snap;
                        samplePlaySnap = playSnap;
                        cameraRig.Reset();
                        camPose = StepDefaultCamera(cameraRig, snap, playSnap, losX, attackSign, dt);
                    }

                    Vector3 downJudge = officials.OfficialPosition(OfficialRole.DownJudge);
                    Vector3 lineJudge = officials.OfficialPosition(OfficialRole.LineJudge);
                    Vector3 referee = officials.OfficialPosition(OfficialRole.Referee);

                    Require(downJudge.Z > sidelineY && lineJudge.Z < -sidelineY,
                        $"DownJudge (+Z) and LineJudge (-Z) must stand on opposite sidelines (djZ={downJudge.Z}, ljZ={lineJudge.Z}).");
                    Require(MathF.Abs(downJudge.X - losX) < 1.25f && MathF.Abs(lineJudge.X - losX) < 1.25f,
                        $"Sideline LOS officials must track LOS pre-snap (losX={losX}, djX={downJudge.X}, ljX={lineJudge.X}).");
                    Require((referee.X - losX) * attackSign < -6.0f && MathF.Abs(referee.Z) >= 6.0f,
                        $"Referee must line up in offensive backfield offset wide laterally (losX={losX}, ref={referee}).");

                    float clearance = Officials.MinimumCameraRayClearance(officials, camPose.Position, carrierOrBall);
                    float refClearance = officials.OfficialCameraRayClearance(OfficialRole.Referee, camPose.Position, carrierOrBall);
                    minCameraClearance = MathF.Min(minCameraClearance, clearance);
                    Require(!officials.WouldOccludeCameraRay(camPose.Position, carrierOrBall, clearanceRadiusMeters: 1.5f) &&
                            refClearance >= 3.5f,
                        $"Officials must not occlude pre-snap camera-to-carrier ray (minClearance={clearance}, refClearance={refClearance}).");

                    initialDownJudgePreSnap = downJudge;
                }
                else if (snap.Phase == ExhibitionPhase.LivePlay)
                {
                    if (!sawLivePlay)
                    {
                        sawLivePlay = true;
                        initialLiveRef = officials.OfficialPosition(OfficialRole.Referee);
                    }

                    if (officials.OfficialGait(OfficialRole.Referee) is { } gait && gait != "Idle")
                    {
                        var ankles = officials.OfficialAnkles(OfficialRole.Referee);
                        Vector3 split = ankles.Left - ankles.Right;
                        if (previousAnkles is { } before)
                        {
                            maxAnkleMotion = MathF.Max(maxAnkleMotion, MathF.Abs(split.Y - (before.Left - before.Right).Y));
                        }

                        previousAnkles = ankles;
                    }

                    float ballAdvance = MathF.Abs(carrierOrBall.X - losX);
                    maxBallMoveX = MathF.Max(maxBallMoveX, ballAdvance);
                    if (ballAdvance > 4.0f)
                    {
                        Vector3 djNow = officials.OfficialPosition(OfficialRole.DownJudge);
                        Vector3 refNow = officials.OfficialPosition(OfficialRole.Referee);
                        if (MathF.Abs(djNow.X - initialDownJudgePreSnap.X) > 1.0f ||
                            refNow.DistanceTo(initialLiveRef) > 1.0f)
                        {
                            sawDrift = true;
                        }
                    }

                    float clearance = Officials.MinimumCameraRayClearance(officials, camPose.Position, carrierOrBall);
                    float refClearance = officials.OfficialCameraRayClearance(OfficialRole.Referee, camPose.Position, carrierOrBall);
                    minCameraClearance = MathF.Min(minCameraClearance, clearance);
                    if (officials.WouldOccludeCameraRay(camPose.Position, carrierOrBall, clearanceRadiusMeters: 1.5f)
                        || refClearance < 3.5f)
                    {
                        string crew = string.Join(", ", Enum.GetValues<OfficialRole>().Select(role =>
                            $"{role}={officials.OfficialPosition(role)}:{officials.OfficialCameraRayClearance(role, camPose.Position, carrierOrBall):F2}"));
                        Require(false, $"Officials must keep the live camera ray clear (cam={camPose.Position}, carrier={carrierOrBall}, {crew}).");
                    }
                }

                if (sawPreSnap && sawLivePlay && sawDrift && tick > 1800 && observedRealSignals.Count >= 2)
                {
                    break;
                }
            }

            Require(sawPreSnap && samplePreSnap is not null && samplePlaySnap is not null,
                "CheckOfficials must observe scrimmage PreSnap.");
            Require(sawLivePlay && maxBallMoveX > 2.0f,
                "CheckOfficials must observe live scrimmage play ball movement.");
            Require(sawDrift,
                "Officials must drift smoothly with live play along sidelines and backfield.");
            Require(maxAnkleMotion > 0.02f,
                $"Officials must use a skinned gait with moving ankles (max change {maxAnkleMotion:F3} m).");

            // Adversarial sideline-sweep check: carrier running directly toward +Z and -Z sidelines must stay unoccluded.
            foreach (float sweepZ in new[] { 14f, -14f })
            {
                PlayerSnapshot qb = samplePlaySnap!.Players[0];
                var sweptPlayers = samplePlaySnap.Players.ToArray();
                sweptPlayers[0] = new PlayerSnapshot(
                    qb.EntityId,
                    qb.PlayerId,
                    qb.TeamId,
                    new System.Numerics.Vector3(qb.PositionMeters.X + 8f, -sweepZ, 0f),
                    qb.VelocityMetersPerSecond,
                    qb.HeadingRadians);
                BallSnapshot carriedBall = new(
                    new FootballId(1),
                    BallPhase.Possessed,
                    qb.PlayerId,
                    sweptPlayers[0].PositionMeters,
                    System.Numerics.Vector3.Zero,
                    System.Numerics.Quaternion.Identity,
                    System.Numerics.Vector3.Zero);
                var sweptPlay = new MatchSnapshot(
                    samplePlaySnap.MatchId,
                    new SimulationTick(samplePlaySnap.Tick.Value + 1),
                    sweptPlayers,
                    new PassingSnapshot(carriedBall, samplePlaySnap.Tick, samplePlaySnap.Passing!.Diagnostics));
                ExhibitionSnapshot liveSnap = samplePreSnap! with
                {
                    Phase = ExhibitionPhase.LivePlay,
                    ActivePlaySnapshot = sweptPlay
                };

                for (int step = 0; step < 90; step++)
                {
                    officials.Sync(liveSnap, sweptPlay, dt);
                }

                Vector3 carrierWorld = PracticeField.Point(sweptPlayers[0].PositionMeters);
                Vector3 advCam = new(carrierWorld.X - 14f * liveSnap.DownDistance.AttackSign, 8.2f, carrierWorld.Z);
                float advClearance = Officials.MinimumCameraRayClearance(officials, advCam, carrierWorld);
                Require(!officials.WouldOccludeCameraRay(advCam, carrierWorld) && advClearance >= 2.5f,
                    $"Referee must stay clear of camera ray on wide sweep (z={sweepZ}, clearance={advClearance}).");
            }

            // Verify committed snapshot signals (Touchdown, FirstDown, Incomplete) and between-play ball spotting.
            int testAttackSign = samplePreSnap!.DownDistance.AttackSign < 0 ? -1 : 1;

            var tdRuling = new PlayRuling(
                PlayOutcomeKind.Touchdown, ScoringKind.Touchdown, samplePreSnap.Possession, 6,
                DeadBallReason.GoalLine, new System.Numerics.Vector3(45.72f * testAttackSign, 0f, 0f),
                45.72f * testAttackSign, 35f, false, samplePreSnap.Possession, false,
                true, false, false, 25, false, ImmutableArray<PenaltyFlag>.Empty, "Touchdown");
            ExhibitionSnapshot tdSnap = samplePreSnap with { Phase = ExhibitionPhase.DeadBall, LastRuling = tdRuling };
            for (int step = 0; step < 30; step++)
            {
                officials.Sync(tdSnap, samplePlaySnap, dt);
            }

            Require(officials.ActiveSignal == OfficialSignal.Touchdown,
                "Committed Touchdown ruling must trigger Touchdown signal.");
            (Vector3 tdLeftHand, Vector3 tdRightHand) = officials.OfficialHandOffsets(OfficialRole.Referee);
            (Vector3 tdLeftDeg, Vector3 tdRightDeg) = officials.OfficialArmRotationsDegrees(OfficialRole.Referee);
            Require(tdLeftHand.Y > 0.35f && tdRightHand.Y > 0.35f &&
                    tdLeftDeg.Z > 150f && tdRightDeg.Z < -150f,
                $"Touchdown signal must raise both arms straight up (leftHand={tdLeftHand}, rightHand={tdRightHand}).");

            var firstDownRuling = new PlayRuling(
                PlayOutcomeKind.Run, ScoringKind.None, null, 0,
                DeadBallReason.DownByContact, new System.Numerics.Vector3(5f * testAttackSign, 0f, 0f),
                5f * testAttackSign, 14f, false, samplePreSnap.Possession, FirstDownEarned: true,
                false, true, false, 40, false, ImmutableArray<PenaltyFlag>.Empty, "First down");
            ExhibitionSnapshot fdSnap = samplePreSnap with { Phase = ExhibitionPhase.BetweenPlays, LastRuling = firstDownRuling };
            for (int step = 0; step < 30; step++)
            {
                officials.Sync(fdSnap, samplePlaySnap, dt);
            }

            Require(officials.ActiveSignal == OfficialSignal.FirstDown,
                "Committed FirstDown ruling must trigger FirstDown signal.");
            (_, Vector3 fdRightHand) = officials.OfficialHandOffsets(OfficialRole.Referee);
            (_, Vector3 fdRightDeg) = officials.OfficialArmRotationsDegrees(OfficialRole.Referee);
            Require(fdRightHand.X * testAttackSign > 0.35f && fdRightDeg.X < -60f,
                $"FirstDown signal must extend one arm downfield in attack direction (rightHand={fdRightHand}, attackSign={testAttackSign}).");

            var incRuling = new PlayRuling(
                PlayOutcomeKind.IncompletePass, ScoringKind.None, null, 0,
                DeadBallReason.IncompletePass, new System.Numerics.Vector3(0f, 0f, 0f),
                0f, 0f, false, samplePreSnap.Possession, false,
                true, false, true, 40, false, ImmutableArray<PenaltyFlag>.Empty, "Incomplete");
            ExhibitionSnapshot incSnap = samplePreSnap with { Phase = ExhibitionPhase.DeadBall, LastRuling = incRuling };
            for (int step = 0; step < 20; step++)
            {
                officials.Sync(incSnap, samplePlaySnap, dt);
            }

            Require(officials.ActiveSignal == OfficialSignal.Incomplete,
                "Committed IncompletePass ruling must trigger Incomplete signal.");
            (Vector3 incLeftA, Vector3 incRightA) = officials.OfficialHandOffsets(OfficialRole.Referee);
            Require(MathF.Abs(incLeftA.Y) < 0.25f && MathF.Abs(incRightA.Y) < 0.25f,
                $"Incomplete signal must keep arms horizontal (left={incLeftA}, right={incRightA}).");
            for (int step = 0; step < 12; step++)
            {
                officials.Sync(incSnap, samplePlaySnap, dt);
            }

            (Vector3 incLeftB, _) = officials.OfficialHandOffsets(OfficialRole.Referee);
            Require(incLeftA.DistanceTo(incLeftB) > 0.04f,
                $"Incomplete signal must wave arms horizontally across frames (delta={incLeftA.DistanceTo(incLeftB)}).");

            // Between-play ball spotting: move LOS downfield by 12 yards and settle BetweenPlays.
            float nextSpotYards = Math.Clamp(samplePreSnap.DownDistance.LineOfScrimmageYardsFromOwnGoal + 12f, 5f, 95f);
            DownDistanceState nextDown = samplePreSnap.DownDistance with
            {
                Down = 1,
                YardsToGain = 10f,
                LineOfScrimmageYardsFromOwnGoal = nextSpotYards,
                LineToGainYardsFromOwnGoal = Math.Min(100f, nextSpotYards + 10f)
            };
            ExhibitionSnapshot spotSnap = samplePreSnap with
            {
                Phase = ExhibitionPhase.BetweenPlays,
                DownDistance = nextDown,
                LastRuling = firstDownRuling
            };
            float expectedNewLosX = FieldScrimmageMarkers.ComputeLayout(nextDown, ExhibitionPhase.BetweenPlays).LosWorldX;
            // The last play may have ended a long way from here: a second to settle on top of the run at an official's pace.
            float run = MathF.Abs(officials.OfficialPosition(OfficialRole.Umpire).X - expectedNewLosX);
            int settle = (int)((1f + run / 8f) / dt);
            for (int step = 0; step < settle; step++)
            {
                officials.Sync(spotSnap, null, dt);
            }

            Vector3 umpireSpot = officials.OfficialPosition(OfficialRole.Umpire);
            Vector3 djSpot = officials.OfficialPosition(OfficialRole.DownJudge);
            Require(MathF.Abs(umpireSpot.X - expectedNewLosX) < 1.5f && MathF.Abs(djSpot.X - expectedNewLosX) < 1.5f,
                $"Officials must move to spot the ball at new LOS between plays (expectedLosX={expectedNewLosX}, umpireX={umpireSpot.X}, djX={djSpot.X}).");

            // Capsule fallback check.
            officials.SetCapsuleFallback(true);
            Require(officials.UseCapsuleFallback, "SetCapsuleFallback(true) must enable capsule mode.");
            foreach (OfficialRole role in Enum.GetValues<OfficialRole>())
            {
                Require(officials.OfficialUsesCapsule(role),
                    $"{role} must switch to capsule fallback when SetCapsuleFallback(true) is called.");
            }

            for (int step = 0; step < 30; step++)
            {
                officials.Sync(tdSnap, samplePlaySnap, dt);
            }

            (Vector3 capsuleLeft, Vector3 capsuleRight) = officials.OfficialHandOffsets(OfficialRole.Referee);
            Require(officials.ActiveSignal == OfficialSignal.Touchdown && capsuleLeft.Y > 0.35f && capsuleRight.Y > 0.35f,
                "Capsule fallback must still show the touchdown signal.");

            officials.SetCapsuleFallback(false);
            Require(!officials.UseCapsuleFallback, "SetCapsuleFallback(false) must restore the player rigs.");
            foreach (OfficialRole role in Enum.GetValues<OfficialRole>())
            {
                Require(!officials.OfficialUsesCapsule(role),
                    $"{role} must restore the player rig when SetCapsuleFallback(false) is called.");
            }

            double liveSyncMicroseconds = liveSyncTicks * 1_000_000.0 / (Stopwatch.Frequency * (double)liveSyncCount);
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_OFFICIALS_CHECK_OK crew={officials.CrewCount} min_cam_clearance={minCameraClearance:F2} max_ball_dx={maxBallMoveX:F2} real_signals={observedRealSignals.Count} ankle_change_m={maxAnkleMotion:F3} crew_sync_us={liveSyncMicroseconds:F1}"));
        }
        finally
        {
            host.RemoveChild(officials);
            officials.QueueFree();
        }
    }

    private static Vector3 ResolveCarrierOrBallWorld(MatchSnapshot playSnap, float losX)
    {
        if (playSnap.Passing is { } passing)
        {
            if (passing.Ball.Owner is { } ownerId)
            {
                foreach (PlayerSnapshot player in playSnap.Players)
                {
                    if (player.PlayerId == ownerId)
                    {
                        Vector3 p = PracticeField.Point(player.PositionMeters);
                        return new Vector3(p.X, 1.0f, p.Z);
                    }
                }
            }

            Vector3 b = PracticeField.Point(passing.Ball.PositionMeters);
            return new Vector3(b.X, Math.Clamp(b.Y, 0.8f, 2.0f), b.Z);
        }

        return new Vector3(losX, 1.0f, 0f);
    }

    private static PlayCameraPose StepDefaultCamera(
        PlayCameraRig rig,
        ExhibitionSnapshot snap,
        MatchSnapshot playSnap,
        float losX,
        int attackSign,
        double dt)
    {
        var subjects = new Vector3[playSnap.Players.Count];
        Vector3 controlledFocus = Vector3.Zero;
        Vector3? ballOwnerFocus = null;
        bool ownerIsDefense = false;
        PlayerId? owner = playSnap.Passing?.Ball.Owner;

        for (int i = 0; i < playSnap.Players.Count; i++)
        {
            PlayerSnapshot p = playSnap.Players[i];
            Vector3 world = PracticeField.Point(p.PositionMeters);
            subjects[i] = new Vector3(world.X, 1.0f, world.Z);
            if (p.PlayerId.Value == 1)
            {
                controlledFocus = subjects[i];
            }

            if (owner is { } ownerId && p.PlayerId == ownerId)
            {
                ballOwnerFocus = subjects[i];
                ownerIsDefense = p.TeamId.Value == 2;
            }
        }

        BallSnapshot? ball = playSnap.Passing?.Ball;
        Vector3 ballPos = ball is { } b ? PracticeField.Point(b.PositionMeters) : new Vector3(losX, 0.2f, 0f);
        Vector3? passLandingPos = playSnap.Passing is { } pSnap &&
            (pSnap.Ball.Phase == BallPhase.InFlight || pSnap.Diagnostics.Outcome != PassOutcome.None) &&
            PassingVisualMath.IsFinite(pSnap.Diagnostics.PredictedLandingMeters)
            ? PracticeField.Point(pSnap.Diagnostics.PredictedLandingMeters)
            : null;
        bool isPreSnap = snap.Phase == ExhibitionPhase.PreSnap;
        var ctx = new PlayCameraContext(
            IsPreSnap: isPreSnap,
            PlayingDefense: false,
            ControlledPlayer: owner ?? new PlayerId(1),
            BallOwner: owner,
            BallPhase: ball?.Phase ?? BallPhase.Possessed,
            BallPosition: ballPos,
            PassTargetPosition: null,
            PreSnapDistance: GameplayFeelConfig.Default.PreSnapDistanceMeters,
            PreSnapPitch: GameplayFeelConfig.Default.PreSnapPitchDegrees,
            SmoothingHz: GameplayFeelConfig.Default.CameraSmoothingHz,
            ShakeEnabled: false,
            ShakeIntensity: 0f,
            LineOfScrimmageX: losX,
            AttackSign: attackSign,
            IsDeadBall: snap.Phase == ExhibitionPhase.DeadBall,
            InspectingPlayArt: false,
            PassOutcome: playSnap.Passing?.Diagnostics.Outcome ?? PassOutcome.None,
            PassLandingPosition: passLandingPos,
            BallOwnerIsDefense: ownerIsDefense);

        return rig.Step(
            in ctx,
            ballOwnerFocus ?? controlledFocus,
            ballOwnerFocus,
            subjects,
            subjects,
            GameplayFeelConfig.Default.FollowDistanceMeters,
            GameplayFeelConfig.Default.FollowPitchDegrees,
            aspect: 16f / 9f,
            elapsedSeconds: (float)dt,
            snap: false,
            paused: false);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool MatchesScaledHue(Color actual, Color reference)
    {
        float actualLen = MathF.Sqrt(actual.R * actual.R + actual.G * actual.G + actual.B * actual.B);
        float refLen = MathF.Sqrt(reference.R * reference.R + reference.G * reference.G + reference.B * reference.B);
        if (actualLen < 0.01f || refLen < 0.01f)
        {
            return false;
        }

        // Ignore nearly neutral greys (all channels within 0.04 of each other) so dark grays never alias faint team shades.
        float chroma = MathF.Max(actual.R, MathF.Max(actual.G, actual.B)) -
            MathF.Min(actual.R, MathF.Min(actual.G, actual.B));
        if (chroma < 0.04f)
        {
            return false;
        }

        Vector3 a = new(actual.R / actualLen, actual.G / actualLen, actual.B / actualLen);
        Vector3 r = new(reference.R / refLen, reference.G / refLen, reference.B / refLen);
        return a.DistanceTo(r) < 0.025f;
    }

    private static float ColorDistance(Color a, Color b)
    {
        float dr = a.R - b.R;
        float dg = a.G - b.G;
        float db = a.B - b.B;
        return MathF.Sqrt(dr * dr + dg * dg + db * db);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Stadium check failed: {message}");
        }
    }
}

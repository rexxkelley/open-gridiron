// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Headless Godot verification routine for M7 Stream D stadium tickets (GF-24, GF-18, GF-20),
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
            boards.SyncForCheck(1.0 / 60.0);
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

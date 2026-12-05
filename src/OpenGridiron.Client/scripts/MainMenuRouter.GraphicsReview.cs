// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Graphics review (<c>-- --graphics-review &lt;dir&gt;</c>): runs a fixed exhibition snap and saves the same set
/// of framed shots on every run (gameplay camera, sideline close-up, broadcast wide, stadium overview, end-zone
/// ground level) with the HUD hidden, so lighting, turf, stadium and material changes can be compared like for
/// like. Presentation only: the fixture submits ordinary game commands and the cameras only read snapshots.
/// </summary>
public sealed partial class MainMenuRouter
{
    private async void RunGraphicsReviewCapture(string outputDir)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
            var config = new ExhibitionConfig(catalog.Teams[0].Id, catalog.Teams[1].Id,
                ControlMode.Human, ControlMode.Human, RulesetCatalog.Pro2025, 42, 900, false);
            StartExhibition(config, GameplayFeelConfig.Default);
            ExhibitionController controller = _exhibition!;
            controller.SetProcess(false);
            PlayCallerChecks.AdvanceToFirstScrimmagePlaySelection(controller, CoinTossChoice.Receive);
            TeamSide attack = controller.Match.Snapshot.Possession;
            TeamSide defend = attack == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

            void Submit(TeamSide side, ExhibitionCommandKind kind, string? play = null)
            {
                if (!controller.TrySubmitGameCommand(side, kind, playId: play))
                {
                    throw new InvalidOperationException($"Graphics review command {kind} was rejected.");
                }

                controller.AdvanceOneAuthoritativeTick();
                controller.PresentActivePlay(0.5);
            }

            void HideInterface()
            {
                // The vignette is part of the camera look, not the interface.
                foreach (Node node in GetTree().Root.FindChildren("*", "CanvasLayer", owned: false))
                {
                    ((CanvasLayer)node).Visible = node.Name == StadiumPresentation.VignetteName;
                }

                // Floating name tags and play-art labels are overlays, not part of the rendered scene.
                foreach (Node node in GetTree().Root.FindChildren("*", "Label3D", owned: false))
                {
                    if (node is Label3D { Billboard: not BaseMaterial3D.BillboardModeEnum.Disabled } tag)
                    {
                        tag.Visible = false;
                    }
                }
            }

            // Frame time on a fixed, static frame with vsync off (GPU bound), so render cost can be compared
            // between builds without simulation noise. Metal does not report GPU timestamps here.
            async Task MeasureGpu(string label)
            {
                await WaitFramesAsync(30);
                var samples = new List<double>();
                ulong last = Time.GetTicksUsec();
                for (int i = 0; i < 300; i++)
                {
                    await WaitFramesAsync(1);
                    ulong now = Time.GetTicksUsec();
                    samples.Add((now - last) / 1000.0);
                    last = now;
                }

                samples.Sort();
                GD.Print(FormattableString.Invariant(
                    $"OPENGRIDIRON_GRAPHICS_FRAME_MS shot={label} median={samples[samples.Count / 2]:F2} p90={samples[samples.Count * 9 / 10]:F2}"));
            }

            async Task Save(string name)
            {
                HideInterface();
                await WaitFramesAsync(6);
                SaveViewportPng(Path.Combine(outputDir, name + ".png"));
            }

            Submit(attack, ExhibitionCommandKind.SelectOffensePlay, "shotgun-outside-zone");
            Submit(defend, ExhibitionCommandKind.SelectDefensePlay, "base-43-cover2");
            controller.Hud.HideBanner();
            await Save("01_gameplay_presnap");

            var camera = new Camera3D { Name = "GraphicsReviewCamera", Far = 2000 };
            controller.AddChild(camera);

            async Task Shot(string name, Vector3 position, Vector3 target, float fov)
            {
                camera.Fov = fov;
                camera.LookAtFromPosition(position, target, Vector3.Up);
                camera.MakeCurrent();
                await Save(name);
            }

            // Position stances at the line, from the sideline and close on a receiver and a linebacker.
            for (int i = 0; i < 40; i++)
            {
                controller.PresentActivePlay(1.0 / 60);
                await WaitFramesAsync(1);
            }

            Vector3 spot = controller.Match.Snapshot.ActivePlaySnapshot?.Passing?.Ball.PositionMeters is { } s
                ? PracticeField.Point(s with { Z = 0 })
                : Vector3.Zero;
            await Shot("11_presnap_formation", spot + new Vector3(-1f, 1.3f, 13f), spot + new Vector3(-2f, 0.7f, 0), 52f);
            async Task Portrait(string name, string role)
            {
                ContactActor? actor = controller.ActivePlayActorsForCheck.Values
                    .Where(candidate => candidate.RoleLabel == role)
                    .MaxBy(candidate => candidate.Root.GlobalPosition.DistanceTo(spot));
                if (actor is not null)
                {
                    Vector3 at = actor.Root.GlobalPosition;
                    Vector3 forward = actor.Root.GlobalBasis.Z.Normalized();
                    Vector3 side = forward.Cross(Vector3.Up).Normalized();
                    await Shot(name, at + forward * 2.6f + side * 2.4f + Vector3.Up * 1.05f, at + Vector3.Up * 0.75f, 38f);
                }
            }

            await Portrait("12_presnap_receiver", "WR");
            await Portrait("13_presnap_linebacker", "LB");
            controller.Hud.HideBanner();

            Submit(attack, ExhibitionCommandKind.Snap);
            for (int i = 0; i < 40; i++)
            {
                controller.AdvanceOneAuthoritativeTick();
            }

            controller.PresentActivePlay(0.5);
            await Save("02_gameplay_live");
            await MeasureGpu("gameplay_live");

            Vector3 ball = controller.Match.Snapshot.ActivePlaySnapshot?.Passing?.Ball.PositionMeters is { } b
                ? PracticeField.Point(b with { Z = 0 })
                : Vector3.Zero;

            // Sideline close-up at chest height with a long lens, as a broadcast handheld would frame it.
            await Shot("03_sideline_closeup", ball + new Vector3(-3f, 1.5f, 11f), ball + new Vector3(0, 1.0f, 0), 24f);
            await MeasureGpu("sideline_closeup");
            await Shot("04_broadcast_wide", new Vector3(ball.X, 16f, 52f), ball + new Vector3(0, 0, -2f), 34f);
            await Shot("05_stadium_overview", new Vector3(-20f, 34f, 50f), new Vector3(6f, 0, 0), 55f);
            await Shot("05b_midfield_paint", new Vector3(-6f, 11f, 21f), new Vector3(0f, 0f, 0.5f), 40f);
            await Shot("06_endzone_ground", new Vector3(-62f, 1.6f, 10f), new Vector3(-20f, 6f, -6f), 62f);
            await Shot("07_player_portrait", ball + new Vector3(1.5f, 1.6f, 4.5f), ball + new Vector3(0, 1.2f, 0), 30f);
            // Helmet emblem, framed side-on from the first helmet decal in the scene.
            if (GetTree().Root.FindChildren("LogoLeft", "Decal", owned: false).FirstOrDefault() is Decal emblem)
            {
                Vector3 at = emblem.GlobalPosition;
                Vector3 outward = emblem.GlobalBasis.Y.Normalized();
                await Shot("08_helmet_emblem", at + outward * 1.1f + Vector3.Up * 0.05f, at, 28f);
            }

            // The east end-zone video board from the field, then a home touchdown celebration with the crowd
            // reacting, a second into it.
            await Shot("09_video_board", new Vector3(20f, 3f, 14f), new Vector3(96f, 24f, 0f), 34f);
            if (controller.GetNodeOrNull<VideoBoards>("VideoBoards") is { } boards)
            {
                boards.Celebrate(OpenGridiron.Contracts.TeamSide.Home, "TOUCHDOWN");
                await ToSignal(GetTree().CreateTimer(1.1), SceneTreeTimer.SignalName.Timeout);
                await Shot("10_score_celebration", new Vector3(20f, 3f, 14f), new Vector3(96f, 24f, 0f), 34f);
            }

            // Dead-ball reactions as if the ball carrier had just scored, a second in, framed on the scorer.
            PlayerId? scorer = controller.Match.Snapshot.ActivePlaySnapshot?.Passing?.Ball.Owner;
            int reacting = controller.PresentScoreReactionsForCheck(scorer, offenseScored: true);
            for (int i = 0; i < 66; i++)
            {
                controller.PresentActivePlay(1.0 / 60);
                await WaitFramesAsync(1);
            }

            if (scorer is { } id && controller.ActivePlayActorsForCheck.TryGetValue(id, out ContactActor? hero))
            {
                Vector3 at = hero.Root.GlobalPosition;
                await Shot("14_touchdown_reactions", at + new Vector3(-2.5f, 1.4f, 7.5f), at + new Vector3(0, 1.0f, 0), 40f);
            }

            GD.Print($"OPENGRIDIRON_ANIMATION_REVIEW reacting={reacting} scorer={scorer?.Value}");

            // The field-goal unit's static preview: holder down, snapper over the ball, kicker at the mark.
            ExhibitionKickPresentation kick = controller.PreviewKickForCheck(KickKind.FieldGoal);
            await ToSignal(GetTree().CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            Vector3 holder = kick.GetActorForCheck(1).Root.GlobalPosition;
            Vector3 snapper = kick.GetActorForCheck(5).Root.GlobalPosition;
            Vector3 toLine = (snapper - holder) with { Y = 0 };
            Vector3 across = toLine.Normalized().Cross(Vector3.Up);
            await Shot("15_field_goal_unit", holder - toLine * 0.25f + across * 7.5f + Vector3.Up * 1.5f,
                holder + toLine * 0.45f + Vector3.Up * 0.6f, 42f);
            Vector3 ahead = toLine.Normalized();
            await Shot("16_field_goal_holder", holder + ahead * 2.4f - across * 1.9f + Vector3.Up * 1.1f,
                holder - across * 0.35f + Vector3.Up * 0.45f, 40f);
            await Shot("17_field_goal_snapper", snapper - ahead * 2.1f + across * 1.1f + Vector3.Up * 2.4f,
                snapper + Vector3.Up * 0.45f, 40f);

            GD.Print($"OPENGRIDIRON_GRAPHICS_REVIEW_OK dir={outputDir}");
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PushError($"OPENGRIDIRON_GRAPHICS_REVIEW_FAIL {ex}");
            GetTree().Quit(1);
        }
    }
}

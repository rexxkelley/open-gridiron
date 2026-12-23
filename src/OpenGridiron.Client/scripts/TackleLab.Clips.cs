// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Clip sheets for authoring (<c>--tackle-lab --clips file.glb --tackle-capture DIR [--names A,B]
/// [--span 0.1~0.6]</c>): every clip of a
/// GLB as a strip of evenly spaced poses, from the side and from the front. The two or three halves of a finish are
/// posed together on one clock, and a clip that handles the ball holds one. <c>--span</c> is the part of the clip to show.
/// </summary>
internal sealed partial class TackleLab
{
    private const int SheetPoses = 8;
    private const float SheetSpacing = 2.3f;

    private async Task CaptureClips(string glb, string directory, string? names, string? span)
    {
        var document = new GltfDocument();
        var state = new GltfState();
        if (document.AppendFromFile(glb, state) != Error.Ok)
        {
            throw new FileNotFoundException("No clip library to show.", glb);
        }

        var cast = new List<(Node3D Model, AnimationPlayer Player)>();
        var balls = new List<Node3D>();
        (Node3D Model, AnimationPlayer Player) Actor(int index)
        {
            while (cast.Count <= index)
            {
                var model = (Node3D)document.GenerateScene(state);
                AddChild(model);
                model.Visible = false;
                StadiumPresentation.PolishPlayer(model);
                var ball = GD.Load<PackedScene>("res://assets/m2/football.glb").Instantiate<Node3D>();
                ball.Name = "LabBall";
                AddChild(ball);
                cast.Add((model, (AnimationPlayer)model.FindChildren("*", "AnimationPlayer", owned: false).First()));
                balls.Add(ball);
            }

            return cast[index];
        }

        var viewport = new SubViewport
        {
            Size = new Vector2I(SheetPoses * 250, 640),
            World3D = GetViewport().World3D,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            Msaa3D = Viewport.Msaa.Msaa4X
        };
        AddChild(viewport);
        // One orthographic strip per view, the second one far enough away not to see the first.
        var camera = new Camera3D
        {
            Current = true,
            Projection = Camera3D.ProjectionType.Orthogonal,
            Size = 2f * SheetSpacing * 640f / 500f,
            Far = 60
        };
        viewport.AddChild(camera);
        float[] part01 = span?.Split('~').Select(value => float.Parse(value, CultureInfo.InvariantCulture)).ToArray() ?? [0f, 1f];
        string[] clips = [.. Actor(0).Player.GetAnimationList()];
        foreach (string clip in clips.Where(clip => names is null || names.Split(',').Contains(clip)))
        {
            string stem = clip.Replace("Carrier", "Tackler", StringComparison.Ordinal);
            if (clip.StartsWith("Finish", StringComparison.Ordinal) && stem != clip && clips.Contains(stem) ||
                clip.Contains("Assist", StringComparison.Ordinal))
            {
                continue;
            }

            string? other = PairedWith(clip);
            if (other is null && Array.Exists(clips, first => PairedWith(first) == clip))
            {
                continue;
            }

            string[] parts = other is not null ? [clip, other] : [.. new[] { clip, clip.Replace("Tackler", "Carrier", StringComparison.Ordinal),
                clip.Replace("Tackler", "Assist", StringComparison.Ordinal) }.Distinct().Where(clips.Contains)];
            bool behind = clip.Contains("RearDrag", StringComparison.Ordinal);
            foreach ((Node3D model, _) in cast)
            {
                model.Visible = false;
            }

            balls.ForEach(static ball => ball.Visible = false);
            var image = Image.CreateEmpty(viewport.Size.X, viewport.Size.Y, false, Image.Format.Rgb8);
            foreach (bool front in new[] { false, true })
            {
                for (int pose = 0; pose < SheetPoses; pose++)
                {
                    Vector3 spot = (front ? Vector3.Right : Vector3.Back) * ((pose - (SheetPoses - 1) * 0.5f) * SheetSpacing);
                    for (int part = 0; part < parts.Length; part++)
                    {
                        (Node3D model, AnimationPlayer player) = Actor(pose * 3 + part);
                        bool turned = part == 1 && !behind;
                        model.Visible = true;
                        model.Transform = new Transform3D(new Basis(Vector3.Up, turned ? Mathf.Pi : 0f),
                            spot + part switch
                            {
                                1 => new Vector3(0.1f, 0f, 0.58f),
                                2 => new Vector3(0.1f, 0f, 1.25f),
                                _ => Vector3.Zero
                            });
                        if (part == 2)
                        {
                            model.Basis = new Basis(Vector3.Up, Mathf.Pi);
                        }

                        Animation animation = player.GetAnimation(parts[part]);
                        player.Play(parts[part], 0);
                        double at = animation.Length * 0.999 * Mathf.Lerp(part01[0], part01[1], pose / (SheetPoses - 1f));
                        if (part == 1 && other is not null)
                        {
                            (Vector3 place, float turn) = Apart(clip, (float)at);
                            model.Transform = new Transform3D(new Basis(Vector3.Up, turn), spot + place);
                        }

                        player.Seek(at, update: true);
                        player.Pause();
                        PlaceLabBall(balls[pose * 3 + part], model, parts[part], (float)at);
                    }
                }

                camera.LookAtFromPosition(front ? new Vector3(0f, 2.2f, 12f) : new Vector3(-12f, 1.4f, 0f),
                    new Vector3(0f, front ? 0.72f : 0.86f, 0f), Vector3.Up);
                for (int wait = 0; wait < 2; wait++)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                }

                Image strip = viewport.GetTexture().GetImage();
                strip.Convert(Image.Format.Rgb8);
                image.BlitRect(strip, new Rect2I(0, 160, strip.GetWidth(), 320), new Vector2I(0, front ? 320 : 0));
            }

            image.SavePng(Path.Combine(directory, clip + ".png"));
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_TACKLE_CLIP {string.Join('+', parts)} {Actor(0).Player.GetAnimation(clip).Length:F2}s"));
        }
    }

    /// <summary>The other half of a clip that was written for two men (paired.py), or null.</summary>
    internal static string? PairedWith(string clip)
    {
        bool left = clip.EndsWith("Left", StringComparison.Ordinal);
        string name = left ? clip[..^4] : clip;
        string? other = name switch
        {
            "PancakeDrive" or "PancakeBoth" or "PancakeLift" or "PancakeSide" or "PancakeSlip" or "PancakeOpen" or "PancakeDouble" or "BullCollapse" => name + "Loser",
            "RushThrow" => "BlockerThrown",
            "CatchToeTap" => "ContestSidelineDefender",
            "CatchBackShoulder" => "ContestBackDefender",
            _ when name.StartsWith("Contest", StringComparison.Ordinal) && name.EndsWith("Receiver", StringComparison.Ordinal) => name[..^8] + "Defender",
            _ => null
        };
        return other is null || name == "PancakeDouble" ? other : left ? other + "Left" : other;
    }

    /// <summary>Where the simulation has about got the second man to, seen from the first, who faces +Z.</summary>
    private static (Vector3 Place, float Turn) Apart(string clip, float seconds)
    {
        ContestKind? contest = clip switch
        {
            _ when clip.StartsWith("CatchToeTap", StringComparison.Ordinal) => ContestKind.Sideline,
            _ when clip.StartsWith("CatchBackShoulder", StringComparison.Ordinal) => ContestKind.BackShoulder,
            _ when clip.StartsWith("Contest", StringComparison.Ordinal) => Enum.Parse<ContestKind>(clip["Contest".Length..clip.IndexOf("Receiver", StringComparison.Ordinal)]),
            _ => null
        };
        if (contest is { } kind)
        {
            (Vector3 written, float turn) = CatchContest.Written(kind);
            return clip.EndsWith("Left", StringComparison.Ordinal) ? (written with { X = -written.X }, -turn) : (written, turn);
        }

        float side = clip.EndsWith("Left", StringComparison.Ordinal) ? 1f : -1f, by = Mathf.Clamp(seconds / 0.4f, 0f, 1f);
        return (clip switch
        {
            _ when clip.StartsWith("PancakeSlip", StringComparison.Ordinal) => new Vector3(side * 0.42f * by, 0f, Mathf.Lerp(0.90f, 0.40f, by)),
            _ when clip.StartsWith("RushThrow", StringComparison.Ordinal) => new Vector3(side * 0.55f * by * by, 0f, 0.84f),
            _ when clip.StartsWith("PancakeDouble", StringComparison.Ordinal) => new Vector3(-side * 0.2f, 0f, 0.95f),
            _ => new Vector3(0f, 0f, 0.94f)
        }, Mathf.Pi);
    }

    /// <summary>The ball as the game would hold it in this clip: in both hands, in one after they part, gone after the release.</summary>
    private static void PlaceLabBall(Node3D ball, Node3D model, string clip, float seconds)
    {
        ball.Visible = ContactAnimationPlan.HoldsBall(clip) && seconds >= ClipMarkers.Seconds(clip, "Secure") &&
            seconds <= ClipMarkers.Seconds(clip, "Release", float.MaxValue) + 0.02f;
        if (ball.Visible)
        {
            var skeleton = (Skeleton3D)model.FindChildren("*", "Skeleton3D", owned: false).First();
            // The importer numbers the bones of every copy it makes after the first.
            int Socket(char side) => Enumerable.Range(0, skeleton.GetBoneCount()).First(bone =>
                skeleton.GetBoneName(bone).StartsWith($"HandSocket.{side}", StringComparison.Ordinal));
            ball.GlobalTransform = BallInHand.Pose(skeleton, Socket('R'), Socket('L'),
                BallInHand.TwoHands(clip, seconds), clip.EndsWith("Left", StringComparison.Ordinal));
        }
    }
}

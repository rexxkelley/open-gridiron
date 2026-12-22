// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Clip sheets for authoring (<c>--tackle-lab --clips file.glb --tackle-capture DIR [--names A,B]</c>): every clip of a
/// GLB as a strip of evenly spaced poses, from the side and from the front. The two or three halves of a finish are
/// posed together on one clock.
/// </summary>
internal sealed partial class TackleLab
{
    private const int SheetPoses = 8;
    private const float SheetSpacing = 2.3f;

    private async Task CaptureClips(string glb, string directory, string? names)
    {
        var document = new GltfDocument();
        var state = new GltfState();
        if (document.AppendFromFile(glb, state) != Error.Ok)
        {
            throw new FileNotFoundException("No clip library to show.", glb);
        }

        var cast = new List<(Node3D Model, AnimationPlayer Player)>();
        (Node3D Model, AnimationPlayer Player) Actor(int index)
        {
            while (cast.Count <= index)
            {
                var model = (Node3D)document.GenerateScene(state);
                AddChild(model);
                model.Visible = false;
                StadiumPresentation.PolishPlayer(model);
                cast.Add((model, (AnimationPlayer)model.FindChildren("*", "AnimationPlayer", owned: false).First()));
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
        string[] clips = [.. Actor(0).Player.GetAnimationList()];
        foreach (string clip in clips.Where(clip => names is null || names.Split(',').Contains(clip)))
        {
            string stem = clip.Replace("Carrier", "Tackler", StringComparison.Ordinal);
            if (clip.StartsWith("Finish", StringComparison.Ordinal) && stem != clip && clips.Contains(stem) ||
                clip.Contains("Assist", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = [.. new[] { clip, clip.Replace("Tackler", "Carrier", StringComparison.Ordinal),
                clip.Replace("Tackler", "Assist", StringComparison.Ordinal) }.Distinct().Where(clips.Contains)];
            bool behind = clip.Contains("RearDrag", StringComparison.Ordinal);
            foreach ((Node3D model, _) in cast)
            {
                model.Visible = false;
            }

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
                        player.Seek(animation.Length * 0.999 * pose / (SheetPoses - 1), update: true);
                        player.Pause();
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
}

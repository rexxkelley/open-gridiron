// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Client;

public sealed partial class MainMenuRouter
{
    private sealed class ReactionShot
    {
        public required string Name;
        public required ContactActor Man;
        public ContactActor? Other;
        public required float Next, Step;
        public readonly List<Image> Frames = [];
    }

    private static Vector3 Middle(ContactActor man) => man.Root.GlobalPosition + (man.OnGround ? man.RestingBody().Offset : Vector3.Zero);

    /// <summary>
    /// Group 10: what players do after the whistle, in an AI game on the ordinary controller. The first time each clip is
    /// cued it is followed from just before to just after, a sheet of twelve. <c>--seed</c>, <c>--clips A,B</c> for only
    /// those, <c>--snaps N</c> scrimmage plays, <c>--seconds S</c>, <c>--temper Expressive</c> to give everybody the same one, <c>--no-images</c> to only count what the game reached.
    /// </summary>
    private async Task CaptureReactions()
    {
        string[] args = OS.GetCmdlineUserArgs();
        ulong seed = ulong.TryParse(ReadOption(args, "--seed"), out ulong asked) ? asked : 42;
        int plays = int.TryParse(ReadOption(args, "--snaps"), out int most) ? most : 40;
        Temper.Only = ReadOption(args, "--temper");
        string[]? only = ReadOption(args, "--clips")?.Split(',');
        bool images = !args.Contains("--no-images", StringComparer.Ordinal);
        ExhibitionController c = StartReview(ControlMode.Ai, ControlMode.Ai, seed);
        ClipTelemetry.Enable();
        var stages = new List<(SubViewport View, Camera3D Camera, Label Label)>();
        for (int i = 0; images && i < 6; i++)
        {
            var view = new SubViewport { Size = new Vector2I(384, 324), World3D = GetViewport().World3D, Msaa3D = Viewport.Msaa.Msaa4X, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            var camera = new Camera3D { Current = true, Fov = 34f, Near = 3.3f, Far = 400f };
            var label = new Label { Position = new Vector2(6, 2) };
            label.AddThemeFontSizeOverride("font_size", 11);
            AddChild(view);
            view.AddChild(camera);
            view.AddChild(label);
            stages.Add((view, camera, label));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var shots = new ReactionShot?[stages.Count];
        AfterPlayChoreography? plan = null;
        int watched = 0;
        float last = 0f;
        // ponytail: wall-clock cap, so a review ends in about a minute whatever the machine; --seconds for a longer look.
        ulong stopAt = Time.GetTicksMsec() + 1000 * (ulong.TryParse(ReadOption(args, "--seconds"), out ulong limit) ? limit : 55);
        c.SetProcess(true);
        while (Time.GetTicksMsec() < stopAt && c.Match.Snapshot.Phase != ExhibitionPhase.Final && (watched < plays || plan is not null || shots.Any(static shot => shot is not null)))
        {
            bool filming = shots.Any(static shot => shot is not null);
            RenderingServer.RenderLoopEnabled = filming;
            Engine.TimeScale = filming || c.Match.Snapshot.Phase == ExhibitionPhase.LivePlay || c.AfterPlayForCheck is not null ? 1 : 6;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (c.AfterPlayForCheck != plan)
            {
                plan = c.AfterPlayForCheck;
                if (plan is not null)
                {
                    watched++;
                    _reviewLog.Add($"play {watched}: {plan.Outcome} {string.Join(',', c.PlayFactsForCheck.Select(static fact => $"{fact.Kind}:{fact.PlayerId.Value}"))} settles {plan.SettledSeconds:F2} | " + string.Join(' ', plan.Cues.Where(static cue => cue.Kind != AfterPlayCueKind.Carry)
                        .Select(static cue => FormattableString.Invariant($"{cue.AtSeconds:F2}:{cue.Player.Value}:{cue.Kind}:{cue.Clip ?? cue.Reaction.ToString()}"))));
                }
            }

            // He finishes what he is doing into the walk to the huddle, so the clock runs on.
            float now = plan?.ElapsedSeconds ?? last + 1f / 60f;
            last = now;
            foreach (AfterPlayCue cue in plan?.Cues ?? [])
            {
                string name = cue.Clip ?? (cue.Kind == AfterPlayCueKind.React ? cue.Reaction.ToString() : "GetUp");
                name = name.EndsWith("Left", StringComparison.Ordinal) ? name[..^4] : name;
                int free = Array.FindIndex(shots, static shot => shot is null);
                if (free < 0 || cue.HoldSeconds <= 0f || cue.AtSeconds < now || cue.AtSeconds > now + 0.25f || seen.Contains(name) || only is not null && !only.Contains(name) ||
                    !c.ActivePlayActorsForCheck.TryGetValue(cue.Player, out ContactActor? man))
                {
                    continue;
                }

                seen.Add(name);
                float length = Math.Clamp(cue.HoldSeconds, 0.6f, 1.8f) + 0.3f;
                shots[free] = new ReactionShot
                {
                    Name = name,
                    Man = man,
                    Next = now,
                    Step = length / 11f,
                    Other = cue.Partner is { } partner ? c.ActivePlayActorsForCheck.GetValueOrDefault(partner) : null
                };
            }

            if (!filming)
            {
                continue;
            }

            for (int i = 0; i < shots.Length; i++)
            {
                if (shots[i] is { } shot && GodotObject.IsInstanceValid(shot.Man.Root))
                {
                    Vector3 at = Middle(shot.Man);
                    at = shot.Other is { } other ? at.Lerp(Middle(other), 0.5f) : at;
                    at.Y = 0.85f;
                    // Pairs from the side, one man from in front of him.
                    Vector3 facing = shot.Man.Root.GlobalBasis.Orthonormalized().Z, side = facing.Cross(Vector3.Up);
                    Vector3 from = shot.Other is null ? facing + side * 0.55f : side + facing * 0.15f;
                    if (shot.Frames.Count == 0)
                    {
                        stages[i].Camera.SetMeta("from", from.Normalized());
                    }

                    stages[i].Camera.LookAtFromPosition(at + stages[i].Camera.GetMeta("from").AsVector3() * 4.3f + Vector3.Up * 0.75f, at, Vector3.Up);
                    stages[i].Label.Text = FormattableString.Invariant($"{shot.Name} P{shot.Man.PlayerId.Value} {now:F2}s\n{shot.Man.PlayingClip}+{shot.Man.LayerClip}\n{shot.Other?.PlayingClip}+{shot.Other?.LayerClip}");
                }
            }

            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            for (int i = 0; i < shots.Length; i++)
            {
                if (shots[i] is not { } shot || now < shot.Next && now >= shot.Next - shot.Step - 0.1f)
                {
                    continue;
                }

                shot.Next += shot.Step;
                shot.Frames.Add(stages[i].View.GetTexture().GetImage());
                if (shot.Frames.Count >= 12)
                {
                    LocomotionReview.SaveSheet(shot.Frames, Path.Combine(_reviewDir, shot.Name + ".png"));
                    shots[i] = null;
                }
            }
        }

        RenderingServer.RenderLoopEnabled = true;
        Engine.TimeScale = 1;
        c.SetProcess(false);
        string[] never = [.. ContactAnimationPlan.AfterPlayLibrary.Clips.Where(static clip => !ClipTelemetry.Starts.ContainsKey(clip))];
        GD.Print($"OPENGRIDIRON_REACTIONS seed={seed} plays={watched} " + string.Join(' ', ClipTelemetry.Starts.Select(static pair => $"{pair.Key}={pair.Value}").Concat(never.Select(static clip => $"{clip}=0"))));
    }
}

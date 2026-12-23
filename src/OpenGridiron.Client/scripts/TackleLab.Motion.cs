// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>
/// Real plays around a chosen moment, for looking at everything that is not a tackle. <c>--motion-capture DIR</c> with
/// <c>--event ContactEngaged|BlockShed|CatchCompleted|Move:Truck|Move:Juke:Failed|...</c> (any committed event, or <c>Snap</c>),
/// <c>--count N</c>, <c>--seed S</c>, <c>--kind pass|run</c>, <c>--who id</c>, <c>--cams</c> and <c>--times</c> as the
/// tackle capture takes them. <c>--coverage --count N</c> plays N whole plays and counts every clip the runtime started.
/// <c>--press Juke:1,Spin:-1</c> presses moves on the carrier's behalf once a man is
/// <c>--within 0.15~0.4</c> seconds, with <c>--speed</c>, <c>--bearing</c>, <c>--goal</c> ranges and <c>--line</c> to choose the situation; <c>--solo</c> hides everybody but the two men it is about. Prints motion measurements over all 22 players and which clips the runtime started.
/// </summary>
internal sealed partial class TackleLab
{
    private static readonly string[] NotScrimmage = ["kickoff", "punt", "field-goal", "qb-kneel", "qb-spike"];
    private double _stanceSeconds = 0.6;
    private static readonly int[] MotionTimes = [-300, -200, -100, 0, 83, 167, 250, 350, 450, 600, 800, 1000];

    private async void CaptureMotion(string[] args, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            AddField();
            ClipTelemetry.Enable();
            _asked = LabSetup.Parse(name => Option(args, name), args.Contains("--lefty", StringComparer.Ordinal));
            _follow = args.Contains("--follow", StringComparer.Ordinal);
            _stanceSeconds = double.TryParse(Option(args, "--wait"), CultureInfo.InvariantCulture, out double wait) ? wait : _stanceSeconds;
            string wanted = Option(args, "--event") ?? "Snap";
            string? kind = Option(args, "--kind");
            int plays = int.TryParse(Option(args, "--count"), out int n) ? n : 3;
            int seed = int.TryParse(Option(args, "--seed"), out int s) ? s : 500;
            PlayerId? who = int.TryParse(Option(args, "--who"), out int id) ? new PlayerId(id) : null;
            string[] cams = (Option(args, "--cams") ?? "orbit").Split(',');
            bool trace = args.Contains("--trace", StringComparer.Ordinal);
            bool images = !args.Contains("--no-images", StringComparer.Ordinal);
            bool solo = args.Contains("--solo", StringComparer.Ordinal);
            int[] times = Option(args, "--times") is { } list
                ? [.. list.Split(',').Select(value => int.Parse(value, CultureInfo.InvariantCulture))]
                : MotionTimes;
            List<(string Name, SubViewport View, Camera3D Camera, Label Label)> viewports = images ? Viewports(cams) : [];
            var total = new MotionMetrics();
            int made = 0;
            MovePress? press = MovePress.Parse(name => Option(args, name));
            kind = press is null ? kind : "run";
            wanted = press is null ? wanted : $"Move:{press.Moves[0].Kind}" + (Option(args, "--ended") is { } ended ? $":{ended}" : string.Empty);
            int[] seeds = Option(args, "--seeds") is { } named ? [.. named.Split(',').Select(int.Parse)] : [.. Enumerable.Range(seed, plays)];
            if (args.Contains("--coverage", StringComparer.Ordinal))
            {
                await (KickLab.Parse(name => Option(args, name)) is { } kicks ? KickCoverage(kicks, seeds) : Coverage(kind, seeds));
                GetTree().Quit(0);
                return;
            }

            IEnumerable<TackleLabTape> tapes = KickLab.Parse(name => Option(args, name)) is { } kick ? kick.Tapes(plays, seed)
                : EventTapes(wanted, kind, who, plays, seed, press);
            string? clips = Option(args, "--clip");
            if (clips is not null)
            {
                tapes = await FirstUses(clips.Split(','), kind, seeds,
                    ulong.TryParse(Option(args, "--search"), out ulong budget) ? budget : SearchMilliseconds);
                ClipTelemetry.Enable();
            }

            foreach (TackleLabTape tape in tapes)
            {
                ulong began = Time.GetTicksMsec();
                Load(tape);
                var metrics = new MotionMetrics();
                metrics.Watch(_view);
                var shots = viewports.ToDictionary(v => v.Name, _ => new List<Image>());
                int next = 0, seen = 0;
                string asked = tape.Name.Split('-')[0];
                RenderingServer.RenderLoopEnabled = false;
                while (clips is not null && RelativeSeconds < times[0] / 1000.0 - 0.3 && !Finished)
                {
                    AdvanceUndrawn();
                }

                RenderingServer.RenderLoopEnabled = true;
                double end = times[^1] / 1000.0;
                // --rise MS gets the runner up again that long after the moment, as the after-play does.
                double rises = double.TryParse(Option(args, "--rise"), CultureInfo.InvariantCulture, out double ms) ? ms / 1000 : double.MaxValue;
                while (RelativeSeconds < end + 0.02 && !Finished)
                {
                    Advance(1.0 / 60);
                    seen += _view.Actors.TryGetValue(tape.Carrier, out ContactActor? he) && (he.PlayingClip == asked || he.LayerClip == asked) ? 1 : 0;
                    if (RelativeSeconds >= rises)
                    {
                        rises = double.MaxValue;
                        _view.BeginGetUp(tape.Carrier, AfterPlayChoreography.GetUpPlaybackScale);
                    }

                    foreach (PlayerSnapshot other in solo ? _current.Players : [])
                    {
                        // Only the two men it is about, for a view nobody stands in.
                        _view.Actors[other.PlayerId].Root.Visible = other.PlayerId == tape.Carrier || other.PlayerId == tape.Tackler;
                    }

                    foreach ((string name, _, Camera3D camera, Label label) in viewports)
                    {
                        Aim(camera, name);
                        label.Text = FormattableString.Invariant(
                            $"{tape.Name}  {RelativeSeconds * 1000:F0} ms\nA {Describe(tape.Carrier)}  B {Describe(tape.Tackler)}\n{(_overlay.HasFlag(TackleOverlay.Duels) ? DuelReadout() : "")}");
                        label.AddThemeFontSizeOverride("font_size", 11);
                    }

                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    if (RelativeSeconds > -0.4)
                    {
                        metrics.Sample(1f / 60f, _current);
                        metrics.SampleBall(_view, _current, 1f / 60f);
                        if (trace && MathF.Abs((float)RelativeSeconds) < 0.4f)
                        {
                            GD.Print(FormattableString.Invariant(
                                $"OPENGRIDIRON_MOTION_TRACE {RelativeSeconds * 1000:F0} {_current.Passing?.Ball.Phase} {(wanted.StartsWith("Move:", StringComparison.Ordinal) ? _view.TraceMove() : _view.TraceCatch(tape.Carrier) + " " + metrics.Palms(_view, tape.Carrier))}"));
                        }
                    }

                    if (next < times.Length && RelativeSeconds * 1000 >= times[next] - 8)
                    {
                        foreach ((string name, SubViewport view, _, _) in viewports)
                        {
                            shots[name].Add(view.GetTexture().GetImage());
                        }

                        next++;
                    }

                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }

                foreach ((string cam, List<Image> frames) in shots)
                {
                    if (frames.Count > 0)
                    {
                        SaveSheet(frames, Path.Combine(directory, $"{tape.Name}_{cam}.png"));
                    }
                }

                made++;
                total.Add(metrics);
                GD.Print($"OPENGRIDIRON_MOTION {tape.Name} {metrics.Summary()} seen={seen} took={(Time.GetTicksMsec() - began) / 1000.0:F1}s");
            }

            GD.Print($"OPENGRIDIRON_MOTION_TOTAL {total.Summary()}");
            GD.Print("OPENGRIDIRON_MOTION_CLIPS " + string.Join(' ', ClipTelemetry.Starts
                .OrderByDescending(static pair => pair.Value).Select(static pair => $"{pair.Key}={pair.Value}")));
            if (_view.KickClipForCheck is { } kicked)
            {
                (float authored, float drawn) = _view.KickContactGapForCheck;
                GD.Print(string.Create(CultureInfo.InvariantCulture, $"OPENGRIDIRON_KICK_CONTACT clip={kicked} authored_gap_m={authored:F3} drawn_gap_m={drawn:F3} late_ms={_view.KickMomentForCheck * 1000:F0} missed_left_up_ahead={_view.KickMissForCheck}"));
            }

            GD.Print($"OPENGRIDIRON_MOTION_OK plays={made} dir={directory}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    /// <summary>
    /// Plays whole plays, one for each of <paramref name="seeds"/>, without drawing them and reports how often the runtime started every clip
    /// in the library, so one that nothing can reach shows as a zero.
    /// </summary>
    private async Task Coverage(string? kind, int[] seeds)
    {
        (PlayDefinition[] offense, PlayDefinition[] defense) = Playbook(kind);
        RenderingServer.RenderLoopEnabled = false;
        ulong began = Time.GetTicksMsec();
        int watched = 0;
        foreach (int number in seeds.TakeWhile(_ => Time.GetTicksMsec() - began < CoverageMilliseconds))
        {
            watched++;
            if (TackleLabTape.Around(offense[number % offense.Length], defense[number * 7 % defense.Length], (ulong)number, "Snap") is { } whole)
            {
                Load(whole);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                while (!Finished)
                {
                    AdvanceUndrawn();
                }
            }
        }

        GD.Print($"OPENGRIDIRON_MOTION_COVERAGE plays={watched} " + string.Join(' ', _view.Actors.First().Value.Clips
            .Union(ClipTelemetry.Starts.Keys).Order(StringComparer.Ordinal)
            .Select(static clip => $"{clip}={ClipTelemetry.Starts.GetValueOrDefault(clip)}")));
    }

    /// <summary>The same for live kicks, with the seeds each clip was first seen on, to go and look at.</summary>
    private async Task KickCoverage(KickLab kicks, int[] seeds)
    {
        RenderingServer.RenderLoopEnabled = false;
        ulong began = Time.GetTicksMsec();
        var seen = new SortedDictionary<string, (int Count, int Seed)>(StringComparer.Ordinal);
        int watched = 0;
        foreach (int number in seeds.TakeWhile(_ => Time.GetTicksMsec() - began < CoverageMilliseconds))
        {
            if (kicks.Tapes(1, number).FirstOrDefault() is not { } tape)
            {
                continue;
            }

            watched++;
            Dictionary<string, int> before = new(ClipTelemetry.Starts);
            Load(tape);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            while (!Finished)
            {
                AdvanceUndrawn();
            }

            foreach ((string clip, int count) in ClipTelemetry.Starts.Where(pair => pair.Value > before.GetValueOrDefault(pair.Key)))
            {
                seen[clip] = (count, seen.TryGetValue(clip, out var first) ? first.Seed : number);
            }
        }

        GD.Print($"OPENGRIDIRON_MOTION_COVERAGE kicks={watched} " +
            string.Join(' ', seen.Select(static pair => $"{pair.Key}={pair.Value.Count}@{pair.Value.Seed}")));
    }

    private static LabSetup _asked = new();
    private bool _follow;

    /// <summary>
    /// The situation asked for instead of whatever the seeds bring: <c>--call id,id</c> and <c>--against id</c> (part of a
    /// name will do), <c>--snap High|Low|WideLeft|WideRight|Bobble</c>, <c>--lefty</c> for a left-handed quarterback, and
    /// <c>--technique Press|SoftPress|Bail|Catch --leverage Inside|Outside|HeadUp --release FootFire --hands Swim</c> for the line.
    /// <c>--skill 0.9:0.5</c> rates the corners and the receivers against them, 0 to 1.
    /// <c>--follow</c> keeps the camera on the first man alone, and <c>--wait S</c> holds the snap that long.
    /// </summary>
    internal sealed record LabSetup(string[]? Offense = null, string[]? Defense = null, SnapKind? Snap = null, bool Lefty = false,
        PressLook? Press = null, (float Corner, float Receiver)? Skill = null)
    {
        public static LabSetup Parse(Func<string, string?> option, bool lefty) => new(option("--call")?.Split(','),
            option("--against")?.Split(','), Enum.TryParse(option("--snap"), ignoreCase: true, out SnapKind snap) ? snap : null, lefty,
            option("--technique") is null && option("--release") is null && option("--hands") is null && option("--leverage") is null ? null
                : new PressLook(Named<PressTechnique>("--technique", option), Named<PressLeverage>("--leverage", option),
                    Named<ReleaseFootwork>("--release", option), Named<ReleaseHands>("--hands", option)),
            option("--skill")?.Split(':') is [{ } corner, { } receiver] ? (float.Parse(corner, CultureInfo.InvariantCulture), float.Parse(receiver, CultureInfo.InvariantCulture)) : null);

        public SlotAbilityOverride[]? Abilities(PlayDefinition offense, PlayDefinition defense) => Skill is not { } skill ? null
            : [.. offense.Slots.Where(static slot => slot.Role == PositionRole.Receiver).Select(slot => Rated(slot.Slot, skill.Receiver)),
                .. defense.Slots.Where(static slot => slot.Role is PositionRole.Cornerback or PositionRole.Safety).Select(slot => Rated(slot.Slot + 11, skill.Corner))];

        private static SlotAbilityOverride Rated(int slot, float skill) => new(slot,
            Contact: ContactAttributes.Reference with { Strength = skill, Grip = skill, Anticipation = skill, Balance = skill, ShedTechnique = skill },
            Intelligence: PlayerIntelligenceProfile.Reference with { TechniqueDiscipline = skill });

        private static T? Named<T>(string name, Func<string, string?> option) where T : struct, Enum =>
            Enum.TryParse(option(name), ignoreCase: true, out T value) ? value : null;

        public static bool Among(string[]? wanted, string id) => wanted is null ||
            wanted.Any(part => id.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private const ulong CoverageMilliseconds = 50_000;
    private const ulong SearchMilliseconds = 32_000;

    /// <summary>Watches real plays until the runtime starts each clip, and returns a tape around that moment.</summary>
    private async Task<List<TackleLabTape>> FirstUses(string[] clips, string? kind, int[] seeds, ulong budget)
    {
        var missing = new HashSet<string>(clips, StringComparer.Ordinal);
        var found = new List<TackleLabTape>();
        var before = new Dictionary<PlayerId, string?>();
        (PlayDefinition[] offense, PlayDefinition[] defense) = Playbook(kind);
        // Drawing is most of the cost of a frame and the search never looks at one.
        RenderingServer.RenderLoopEnabled = false;
        ulong began = Time.GetTicksMsec();
        int watched = 0;
        // Everything to do with a catch comes after the throw; the rest needs the whole play.
        string from = clips.All(static clip => clip.StartsWith("Catch", StringComparison.Ordinal) ||
            clip.StartsWith("Breakup", StringComparison.Ordinal) || clip.StartsWith("Contest", StringComparison.Ordinal)) ? "PassReleased" : "Snap";
        foreach (int number in seeds.TakeWhile(_ => missing.Count > 0 && Time.GetTicksMsec() - began < budget))
        {
            watched++;
            PlayDefinition play = offense[number % offense.Length], call = defense[number * 7 % defense.Length];
            if (TackleLabTape.Around(play, call, (ulong)number, from, look: _asked.Press, abilities: _asked.Abilities(play, call)) is not { } whole)
            {
                continue;
            }

            Load(whole);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            before.Clear();
            while (!Finished && missing.Count > 0)
            {
                AdvanceUndrawn();
                foreach ((PlayerId id, ContactActor actor) in _view.Actors)
                {
                    string? now = actor.LayerClip is { } layer && missing.Contains(layer) ? layer : actor.PlayingClip;
                    if (now is not null && now != before.GetValueOrDefault(id) && missing.Remove(now) &&
                        TackleLabTape.Around(play, call, (ulong)number, from, id, whole.FirstStep + Math.Max(0, _step - 1),
                            look: _asked.Press, abilities: _asked.Abilities(play, call)) is { } tape)
                    {
                        found.Add(tape.Named($"{now}-{play.Id}-{number}"));
                    }

                    before[id] = now;
                }
            }
        }

        RenderingServer.RenderLoopEnabled = true;
        GD.Print($"OPENGRIDIRON_MOTION_UNSEEN plays={watched} {string.Join(' ', missing)}");
        return found;
    }

    private string Describe(PlayerId player) =>
        _view.Actors.TryGetValue(player, out ContactActor? actor) ? $"{actor.RoleLabel}{player.Value} {actor.PlayingClip}{(actor.LayerClip is { } layer ? "+" + layer : "")} {_current.Intelligence?.Players.FirstOrDefault(row => row.Player == player).Kind}" : "-";

    private List<(string Name, SubViewport View, Camera3D Camera, Label Label)> Viewports(string[] cams)
    {
        var viewports = new List<(string, SubViewport, Camera3D, Label)>();
        foreach (string cam in cams)
        {
            var viewport = new SubViewport
            {
                Size = new Vector2I(384, 324),
                World3D = GetViewport().World3D,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
                Msaa3D = Viewport.Msaa.Msaa4X
            };
            AddChild(viewport);
            var camera = new Camera3D { Current = true, Far = 400 };
            viewport.AddChild(camera);
            var label = new Label { Position = new Vector2(6, 2) };
            label.AddThemeColorOverride("font_outline_color", Colors.Black);
            label.AddThemeConstantOverride("outline_size", 5);
            viewport.AddChild(label);
            viewports.Add((cam, viewport, camera, label));
        }

        return viewports;
    }

    private static (PlayDefinition[] Offense, PlayDefinition[] Defense) Playbook(string? kind)
    {
        string root = PlayOptionsParser.FindPlaysRoot();
        PlayDefinition[] offense = [.. Directory.GetFiles(root, "*.offense.json").Order(StringComparer.Ordinal)
            .Where(static path => !NotScrimmage
                .Any(skip => Path.GetFileName(path).StartsWith(skip, StringComparison.Ordinal)))
            .Select(PlaybookLoader.LoadFile)
            .Where(play => (kind is null || play.Kind.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase)) && LabSetup.Among(_asked.Offense, play.Id))];
        PlayDefinition[] defense = [.. Directory.GetFiles(root, "*.defense.json").Order(StringComparer.Ordinal)
            .Where(static path => !NotScrimmage
                .Any(skip => Path.GetFileName(path).StartsWith(skip, StringComparison.Ordinal)))
            .Select(PlaybookLoader.LoadFile)
            .Where(static play => LabSetup.Among(_asked.Defense, play.Id))];
        return (offense, defense);
    }

    private static IEnumerable<TackleLabTape> EventTapes(string wanted, string? kind, PlayerId? who, int count, int seed,
        MovePress? press)
    {
        (PlayDefinition[] offense, PlayDefinition[] defense) = Playbook(kind);
        // A ball comes loose once in fifty plays.
        int search = wanted.StartsWith("Recover", StringComparison.Ordinal) || wanted.StartsWith("Pile", StringComparison.Ordinal) || wanted.StartsWith("Fumble", StringComparison.Ordinal) ? 700 : 40;
        ulong began = Time.GetTicksMsec();
        for (int i = 0, made = 0; made < count && i < count * search && Time.GetTicksMsec() - began < SearchMilliseconds; i++)
        {
            int number = seed + i;
            if (TackleLabTape.Around(offense[number % offense.Length], defense[number * 7 % defense.Length],
                    (ulong)number, wanted, who, press: press?.Fresh(), snap: _asked.Snap, look: _asked.Press, abilities: _asked.Abilities(offense[number % offense.Length], defense[number * 7 % defense.Length])) is { } tape)
            {
                made++;
                yield return tape;
            }
        }
    }
}

/// <summary>How the drawn bodies move: feet that slide while they bear weight, pops, and engaged pairs' hands.</summary>
internal sealed class MotionMetrics
{
    private sealed class Body
    {
        public required PlayerId Id;
        public required ContactActor Actor;
        public required TackleRagdollModifier Ragdoll;
        public TackleBodyPose Pose;
        public Vector3 PalmL, PalmR;
        public bool Fresh;
        public Vector3[]? Last;
        public Vector3[]? LastVelocity;
    }

    private readonly List<Body> _bodies = [];
    private readonly List<float> _slides = [];
    private readonly List<float> _engagedSlides = [];
    private readonly List<float> _jerks = [];
    private readonly List<float> _handGaps = [];
    private readonly List<float> _overlaps = [];
    private float _worst;
    private string _worstAt = "-";

    public void Watch(ContactView view)
    {
        foreach ((PlayerId id, ContactActor actor) in view.Actors)
        {
            if (actor.Hands?.Skeleton is not { } skeleton)
            {
                continue;
            }

            PlayerHands hands = actor.Hands;
            var body = new Body { Id = id, Actor = actor, Ragdoll = skeleton.GetChildren().OfType<TackleRagdollModifier>().Single() };
            skeleton.SkeletonUpdated += () =>
            {
                body.Pose = body.Ragdoll.CaptureLivePose();
                (body.PalmR, body.PalmL) = (hands.Palm(true), hands.Palm(false));
                body.Fresh = true;
            };
            _bodies.Add(body);
        }
    }

    public void Sample(float dt, MatchSnapshot snapshot)
    {
        IReadOnlyList<EngagementSnapshot> pairs = snapshot.Contact?.Engagements ?? [];
        foreach (Body body in _bodies)
        {
            if (!body.Fresh)
            {
                continue;
            }

            TackleBodyPose p = body.Pose;
            Vector3[] now = [p.Head, p.Chest, p.Pelvis, p.KneeL, p.KneeR, p.AnkleL, p.AnkleR, p.WristL, p.WristR];
            if (body.Last is { } last)
            {
                var velocity = new Vector3[now.Length];
                float jerk = 0;
                for (int i = 0; i < now.Length; i++)
                {
                    velocity[i] = (now[i] - last[i]) / dt;
                    if (body.LastVelocity is { } before && velocity[i].DistanceTo(before[i]) is var jump && jump > jerk)
                    {
                        jerk = jump;
                        if (jump > _worst)
                        {
                            _worst = jump;
                            _worstAt = $"{body.Id.Value}.{i} {body.Actor.PlayingClip}";
                        }
                    }
                }

                _jerks.Add(jerk);
                bool engaged = pairs.Any(pair => pair.Blocker == body.Id || pair.Defender == body.Id);
                foreach (int foot in new[] { 5, 6 })
                {
                    if (p.Pelvis.Y > 0.6f && now[foot].Y < 0.125f && last[foot].Y < 0.125f)
                    {
                        float slide = new Vector2(now[foot].X - last[foot].X, now[foot].Z - last[foot].Z).Length() / dt;
                        (engaged ? _engagedSlides : _slides).Add(slide);
                    }
                }

                body.LastVelocity = velocity;
            }

            body.Last = now;
        }

        foreach (EngagementSnapshot pair in pairs)
        {
            if (_bodies.Find(b => b.Id == pair.Blocker) is { Fresh: true } blocker &&
                _bodies.Find(b => b.Id == pair.Defender) is { Fresh: true } defender)
            {
                TackleBodyPose a = blocker.Pose, b = defender.Pose;
                _handGaps.Add(MathF.Max(0, MathF.Min(Gap(a.WristL, b), Gap(a.WristR, b)) - 0.22f));
                Vector3[] near = Geometry3D.GetClosestPointsBetweenSegments(a.Pelvis, a.Chest, b.Pelvis, b.Chest + Vector3.Up * 1e-4f);
                _overlaps.Add(MathF.Max(0, 0.33f - near[0].DistanceTo(near[1])));
            }
        }
    }

    internal string Palms(ContactView view, PlayerId player)
    {
        ContactActor actor = view.Actors[player];
        Basis frame = actor.Root.GlobalBasis.Orthonormalized().Inverse();
        return _bodies.Find(b => b.Id == player) is { } body
            ? $"R={(frame * (body.PalmR - actor.Root.GlobalPosition)).ToString("F2")} L={(frame * (body.PalmL - actor.Root.GlobalPosition)).ToString("F2")} " +
              FormattableString.Invariant($"hip={body.Pose.Pelvis.Y:F2} head={(frame * (body.Pose.Head - actor.Root.GlobalPosition)).ToString("F2")} feet={(frame * (body.Pose.AnkleL - actor.Root.GlobalPosition)).ToString("F2")}{(frame * (body.Pose.AnkleR - actor.Root.GlobalPosition)).ToString("F2")} {actor.PlayingClip}") : "";
    }

    private Vector3? _ballAt;
    private Vector3 _ballSpeed;
    private float _sinceCaught = 1f;
    private readonly List<float> _ballPops = [];
    private readonly List<float> _palmGaps = [];

    /// <summary>The ball around a catch: how sharply it changes course as drawn, and how far the nearer palm is from it.</summary>
    public void SampleBall(ContactView view, MatchSnapshot snapshot, float dt)
    {
        Vector3 now = view.Ball.Root.GlobalPosition;
        bool flying = snapshot.Passing?.Ball.Phase == BallPhase.InFlight;
        ContactActor? owner = snapshot.Passing?.Ball.Owner is { } id ? view.Actors.GetValueOrDefault(id) : null;
        _sinceCaught = flying ? 0f : _sinceCaught + dt;
        if (_ballAt is { } before)
        {
            Vector3 speed = (now - before) / dt;
            if (!flying && owner is not null && _sinceCaught < 0.35f)
            {
                _ballPops.Add((speed - _ballSpeed).Length() * dt * 100f);
                if (_sinceCaught is > 0.15f and < 0.3f && _bodies.Find(b => b.Actor == owner) is { } body)
                {
                    // By now it has to be in his hands.
                    _palmGaps.Add(MathF.Min(body.PalmR.DistanceTo(now), body.PalmL.DistanceTo(now)));
                }
            }

            _ballSpeed = speed;
        }

        _ballAt = now;
    }

    public void Add(MotionMetrics other)
    {
        _ballPops.AddRange(other._ballPops);
        _palmGaps.AddRange(other._palmGaps);
        _slides.AddRange(other._slides);
        _engagedSlides.AddRange(other._engagedSlides);
        _jerks.AddRange(other._jerks);
        _handGaps.AddRange(other._handGaps);
        _overlaps.AddRange(other._overlaps);
        if (other._worst > _worst)
        {
            (_worst, _worstAt) = (other._worst, other._worstAt);
        }
    }

    public string Summary() => FormattableString.Invariant(
        $"slide_mps={Q(_slides, .5f):F2}/{Q(_slides, .9f):F2} engaged_slide={Q(_engagedSlides, .5f):F2}/{Q(_engagedSlides, .9f):F2} jerk={Q(_jerks, .5f):F2}/{Q(_jerks, .99f):F1} worst={_worst:F0} ({_worstAt}) hand_gap_cm={Q(_handGaps, .5f) * 100:F1}/{Q(_handGaps, .9f) * 100:F1} overlap_cm={Q(_overlaps, .5f) * 100:F1}/{Q(_overlaps, .9f) * 100:F1} catch_ball_step_cm={Q(_ballPops, .5f):F1}/{Q(_ballPops, .98f):F1} catch_palm_cm={Q(_palmGaps, .5f) * 100:F1}/{Q(_palmGaps, .9f) * 100:F1} n={_jerks.Count}");

    private static float Q(List<float> values, float at)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        values.Sort();
        return values[Math.Min(values.Count - 1, (int)(values.Count * at))];
    }

    /// <summary>From a wrist to the nearest point of a torso's axis, shoulder line or arm.</summary>
    private static float Gap(Vector3 hand, in TackleBodyPose b) => MathF.Min(
        MathF.Min(Distance(hand, b.Pelvis, b.Chest), Distance(hand, b.ShoulderL, b.ShoulderR)),
        MathF.Min(Distance(hand, b.ShoulderL, b.ElbowL), Distance(hand, b.ShoulderR, b.ElbowR)));

    private static float Distance(Vector3 point, Vector3 a, Vector3 b) =>
        Geometry3D.GetClosestPointToSegment(point, a, b).DistanceTo(point);
}

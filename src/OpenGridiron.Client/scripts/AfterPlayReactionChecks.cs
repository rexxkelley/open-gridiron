// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// The after-play director over a few thousand made-up plays: what a man does has to have happened, there is a clip for it, it is
/// over in time, few do anything at once, two men who meet do meet, and the same play is always followed by the same things.
/// </summary>
internal static class AfterPlayReactionChecks
{
    private const float Frame = 1f / 60f;
    private static readonly string[] Roles = ["QB", "RB", "WR", "WR", "TE", "WR", "T", "G", "C", "G", "T", "DE", "DT", "DT", "DE", "LB", "MLB", "LB", "CB", "CB", "S", "S"];
    private static readonly string[] Drops = ["ReceiverSelfTap", "ReceiverDropFrustration"];

    public static void Run(Node3D host)
    {
        CheckClips(host);
        var shown = new SortedSet<string>(StringComparer.Ordinal);
        int met = 0, helped = 0;
        for (int number = 0; number < 2400; number++)
        {
            Follow(number, shown, ref met, ref helped);
        }

        string[] never = [.. AfterPlayChoreography.Frames.Keys.Where(clip => clip != "RollToKneel" && !shown.Contains(clip))];
        Require(never.Length == 0, $"Every reaction follows some play, but not {string.Join(' ', never)}.");
        Require(met > 100 && helped > 100, $"Men meet ({met}) and help each other up ({helped}).");
        GD.Print($"OPENGRIDIRON_AFTER_PLAY_REACTIONS_OK plays=2400 clips={shown.Count} meetings={met} helped_up={helped}");
    }

    private static void CheckClips(Node3D host)
    {
        var actor = new ContactActor(host, new PlayerSnapshot(new EntityId(711), new PlayerId(14), new TeamId(2), default, default, 0),
            new Color("#1d4ed8"), allowRig: true, 1.83f, 0.35f, "CB");
        try
        {
            AnimationPlayer player = actor.Root.FindChildren("*", "AnimationPlayer", owned: false).OfType<AnimationPlayer>().Single();
            var lengths = player.GetAnimationList().ToDictionary(static name => name.Split('/')[^1], name => player.GetAnimation(name).Length);
            foreach ((string clip, int frames) in AfterPlayChoreography.Frames)
            {
                string[] named = clip.StartsWith("TeammateHelpUp", StringComparison.Ordinal) ? [clip + "Helper", clip + "Helped"]
                    : AfterPlayChoreography.Meetings.ContainsKey(clip) ? [clip + "First", clip + "Second"] : [clip];
                foreach (string name in named)
                {
                    Require(lengths.TryGetValue(name, out double length) && Math.Abs(length * 60f - frames) <= 1.5f,
                        $"{name} is {length * 60f:F0} frames long; the director reckons with {frames}.");
                }
            }
        }
        finally
        {
            host.RemoveChild(actor.Root);
            actor.Root.QueueFree();
        }
    }

    private static void Follow(int number, SortedSet<string> shown, ref int met, ref int helped)
    {
        var random = new Random(number);
        AfterPlayOutcome outcome = (number % 6) switch { 0 or 1 or 2 => AfterPlayOutcome.Tackle, 3 or 4 => AfterPlayOutcome.Incomplete, _ => number % 4 == 1 ? AfterPlayOutcome.Touchdown : AfterPlayOutcome.Tackle };
        bool tackle = outcome == AfterPlayOutcome.Tackle, sacked = tackle && random.Next(5) == 0, turnover = tackle && !sacked && random.Next(8) == 0;
        bool dropped = outcome == AfterPlayOutcome.Incomplete && random.Next(3) == 0, wild = !dropped && outcome == AfterPlayOutcome.Incomplete && random.Next(2) == 0;
        bool brief = random.Next(6) == 0, first = tackle && !sacked && !turnover && random.Next(3) == 0;
        PlayerId carrier = new(turnover ? 19 : sacked ? 1 : 3), tackler = new(turnover ? 3 : 16);
        var players = new PlayerSnapshot[22];
        for (int i = 0; i < 22; i++)
        {
            bool offense = i < 11;
            players[i] = new PlayerSnapshot(new EntityId(i + 1), new PlayerId(i + 1), new TeamId(offense ? 1 : 2),
                new FieldPoint(random.NextSingle() * 14f - 4f, random.NextSingle() * 24f - 12f, 0f),
                new FieldPoint(random.NextSingle() * 4f - 2f, random.NextSingle() * 4f - 2f, 0f), offense ? 0 : -Math.PI);
        }

        Beside(tackler.Value, new FieldPoint(0.6f, 0.2f, 0f));
        // Standing next to him, a man of his own side.
        Beside(turnover ? 20 : 4, new FieldPoint(-1.6f, 1.2f, 0f));
        var men = Enumerable.Range(1, 22).ToDictionary(static id => new PlayerId(id), id => new AfterPlayMan(Roles[id - 1], random.NextSingle() * 0.9f, random.Next(), null));
        var story = new AfterPlayStory(random.Next(1, 5), random.NextSingle() * 6f - 1f, random.NextSingle(), brief)
        {
            Passer = new PlayerId(1),
            Tackler = tackle ? tackler : null,
            Sacked = sacked,
            Dropped = dropped,
            Uncatchable = wild,
            NearPick = !dropped && !wild && random.Next(3) == 0,
            Fumbler = turnover && random.Next(2) == 0 ? new PlayerId(2) : null,
            Beaten = random.Next(2) == 0 ? new PlayerId(20) : null,
            MissedBlock = sacked ? new PlayerId(8) : null,
            BallInLeftArm = random.Next(2) == 0,
            Men = men
        };
        PlayerId[] grounded = tackle ? [carrier, tackler] : [];
        var setup = new AfterPlaySetup(new MatchSnapshot(new MatchId(9), new SimulationTick(240), players), 11, outcome, players[carrier.Value - 1].PositionMeters, 1,
            turnover, first, first ? 12f + random.Next(20) : random.Next(-4, 9), true, outcome == AfterPlayOutcome.Incomplete ? null : carrier, new PlayerId(3),
            outcome == AfterPlayOutcome.Incomplete && !dropped && !wild ? new PlayerId(19) : null, turnover && story.Fumbler is null, grounded, (ulong)number * 7919, Story: story);
        string label = $"Play {number} ({outcome}{(sacked ? " sack" : "")}{(first ? " first down" : "")}{(turnover ? " turnover" : "")}{(brief ? " hurrying" : "")})";
        AfterPlayChoreography plan = new(setup), again = new(setup);
        Require(plan.Cues.SequenceEqual(again.Cues), $"{label} is followed by the same things every time.");

        // The bodies came to rest somewhere a little different from where they were hit.
        var slid = new System.Numerics.Vector2(random.NextSingle() * 2f - 1f, random.NextSingle() * 2f - 1f);
        string lies = random.Next(3) switch { 0 => "Prone", 1 => "Seated", _ => "Kneeling" };
        float most = outcome == AfterPlayOutcome.Touchdown ? AfterPlayChoreography.MaxTouchdownSeconds : brief ? AfterPlayChoreography.MaxSettleSeconds : AfterPlayChoreography.MaxHelpedSeconds;
        FieldPoint[] last = [.. plan.Sample().Players.Select(static player => player.PositionMeters)];
        var reacting = new HashSet<PlayerId>();
        while (!plan.Settled)
        {
            foreach (AfterPlayCue cue in plan.Advance(Frame))
            {
                Check(cue);
                if (cue.Kind == AfterPlayCueKind.Rest)
                {
                    plan.ReportRest(cue.Player, slid, players[cue.Player.Value - 1].HeadingRadians, lies);
                }

                if (cue.Kind == AfterPlayCueKind.GetUp || cue is { Kind: AfterPlayCueKind.Together, Clip: { } family } && family.StartsWith("TeammateHelpUp", StringComparison.Ordinal))
                {
                    PlayerId rises = cue.Kind == AfterPlayCueKind.GetUp ? cue.Player : cue.Partner!.Value;
                    plan.AnchorRestingBody(rises, slid, players[rises.Value - 1].HeadingRadians);
                    // His root goes to where his body is on the frame he starts to rise.
                    last[rises.Value - 1] = plan.Sample().Players[rises.Value - 1].PositionMeters;
                }

                if (cue is { Kind: AfterPlayCueKind.Together, Partner: { } partner, Clip: { } pair })
                {
                    IReadOnlyList<PlayerSnapshot> now = plan.SampleAt(plan.ElapsedSeconds + 0.45f).Players;
                    float apart = FieldPoint.Distance(now[cue.Player.Value - 1].PositionMeters, now[partner.Value - 1].PositionMeters);
                    // The two bodies close the last of it themselves (ContactView.PresentTogether).
                    Require(MathF.Abs(apart - AfterPlayChoreography.Meetings[pair]) < 0.85f, $"{label}: {pair} finds them {apart:F2} m apart.");
                    foreach ((PlayerSnapshot man, PlayerSnapshot other) in new[] { (now[cue.Player.Value - 1], now[partner.Value - 1]), (now[partner.Value - 1], now[cue.Player.Value - 1]) })
                    {
                        FieldPoint way = other.PositionMeters - man.PositionMeters;
                        double off = Math.Abs(FieldCoordinates.NormalizeHeadingRadians(Math.Atan2(way.Y, way.X) - man.HeadingRadians));
                        Require(off < 1.0, $"{label}: {pair}, and P{man.PlayerId.Value} looks {off * 57.3:F0} degrees past P{other.PlayerId.Value}.");
                    }

                    (met, helped) = pair.StartsWith("TeammateHelpUp", StringComparison.Ordinal) ? (met, helped + 1) : (met + 1, helped);
                }
            }

            IReadOnlyList<PlayerSnapshot> poses = plan.Sample().Players;
            for (int i = 0; i < 22; i++)
            {
                float speed = FieldPoint.Distance(poses[i].PositionMeters, last[i]) * 60f;
                Require(speed < 9f, $"{label}: P{i + 1} does not jump ({speed:F1} m/s at {plan.ElapsedSeconds:F2} s).");
                last[i] = poses[i].PositionMeters;
            }
        }

        Require(plan.SettledSeconds <= most + 1e-3f, $"{label} is over in {plan.SettledSeconds:F2} s; {most:F1} is as long as anybody waits.");
        Require(reacting.Count <= 9, $"{label}: {reacting.Count} men make something of it at once.");

        void Beside(int id, FieldPoint offset)
        {
            PlayerSnapshot man = players[id - 1];
            players[id - 1] = new PlayerSnapshot(man.EntityId, man.PlayerId, man.TeamId, players[carrier.Value - 1].PositionMeters + offset, man.VelocityMetersPerSecond, man.HeadingRadians);
        }

        void Check(AfterPlayCue cue)
        {
            if (cue.Clip is not { } clip)
            {
                return;
            }

            string plain = clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip;
            shown.Add(plain);
            bool pair = cue.Kind == AfterPlayCueKind.Together;
            Require(ContactAnimationPlan.AllClips.Contains(pair ? clip + (plain.StartsWith("TeammateHelpUp", StringComparison.Ordinal) ? "Helper" : "First") : clip), $"{label} asks for {clip}, which there is not.");
            Require(!plain.StartsWith("FirstDown", StringComparison.Ordinal) || first && cue.Player == carrier, $"{label}: {clip} without a first down.");
            Require(!plain.StartsWith("Sack", StringComparison.Ordinal) && plain is not ("QBPressureFrustration" or "LinemanMissedBlock") || sacked, $"{label}: {clip} without a sack.");
            Require(!Drops.Contains(plain) || dropped, $"{label}: {clip} without a drop.");
            Require(!plain.StartsWith("PassBreakup", StringComparison.Ordinal) || outcome == AfterPlayOutcome.Incomplete && !dropped && !wild, $"{label}: {clip} without a breakup.");
            Require(plain != "FourthDownStop" || story.Down >= 4 && !first, $"{label}: {clip} with downs to spare.");
            Require(plain != "FumbleFrustration" || cue.Player == story.Fumbler, $"{label}: {clip} from a man who has not lost it.");
            Require(!pair || !brief, $"{label}: {clip} with the clock running.");
            if (cue.Kind == AfterPlayCueKind.Act && !Ambient.Contains(plain))
            {
                reacting.Add(cue.Player);
            }
        }
    }

    private static readonly HashSet<string> Ambient = new(StringComparer.Ordinal)
    {
        "AdjustGloves", "AdjustHelmet", "AdjustShoulderPads", "BrushOffJersey", "CatchBreath", "CommunicateAssignment", "HandsOnHips", "HandsOnKnees",
        "LookToSideline", "PointToTeammate", "ShakeOutArms", "TurnAndReset"
    };

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

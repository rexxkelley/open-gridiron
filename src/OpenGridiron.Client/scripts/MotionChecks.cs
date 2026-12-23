// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Everything a player does that is not a tackle, run with <c>--tackle-check</c>: that the choice of a catch follows the
/// ball and mirrors, that a turn is drawn as deep and to the side it was made, and that whole real plays reach every
/// family of clips, present the same way twice and keep every body finite.
/// </summary>
internal static class MotionChecks
{
    private const double Tick = 1.0 / 60;

    // Whole plays that between them block, rush, hand off, pitch, fake, throw, catch, contest, pancake and run.
    private static readonly int[] Seeds = [531, 467, 447, 151, 556, 636, 654, 551, 606];

    private static readonly string[] Families =
    [
        "PassSet", "PassProtect", "BlockFit", "BlockFireOut", "BlockPunch", "BlockBeaten", "DoubleTeam", "RushGetOff", "RushFight",
        "RushRip", "RushSwim", "Shed", "Catch", "Breakup", "RunRelease", "CutPlant", "CutSharp", "StopSink", "HipOpen", "BreakForward",
        "CenterSnap", "QBSnap", "QBSet", "QBThrow", "QBPump", "QBTuck", "QBGive", "RBTake", "QBPull", "QBFake", "RBFake", "QBPitch", "RBPitch",
        "Contest", "Pancake", "BullCollapse", "RushThrow"
    ];

    public static void Run(TackleLab lab)
    {
        CheckCatchChoice();
        CheckContests();
        CheckAccents(lab);
        CheckPlays(lab);
        GD.Print("OPENGRIDIRON_MOTION_OK");
    }

    private static void CheckCatchChoice()
    {
        Vector3 ahead = new(0, 0, -15), chasing = new(-2.5f, 0, 12);
        (string Clip, CatchFacts Facts)[] cases =
        [
            ("CatchChest", Ball(0f, 1.30f, 0.35f, ahead, 1f)),
            // Standing, he turns to it; only a man running away from it takes it over his shoulder.
            ("CatchAcrossLeft", Ball(0.1f, 1.40f, 0.30f, chasing, 1f)),
            ("CatchHighRun", Ball(0f, 1.85f, 0.30f, ahead, 5f)),
            ("CatchLowRun", Ball(0f, 0.60f, 0.40f, ahead, 5f)),
            ("CatchOverShoulderLeft", Ball(0.1f, 1.40f, 0.30f, chasing, 7f)),
            ("CatchOverShoulderDeepLeft", Ball(0.1f, 1.80f, 0.30f, chasing, 7f)),
            ("CatchAcrossLeft", Ball(0.2f, 1.30f, 0.30f, new(-14, 0, -4), 5f)),
            ("CatchOneHandLeft", Ball(0.75f, 1.30f, 0.30f, ahead, 5f)),
            ("CatchBehindLeft", Ball(0.3f, 1.30f, -0.30f, ahead, 5f)),
            ("CatchBackShoulderLeft", Ball(0.3f, 1.30f, -0.30f, new(-14, 0, -2), 5f)),
            ("CatchJump", Ball(0f, 2.30f, 0.20f, ahead, 1f)),
            ("CatchJump", Ball(0f, 1.95f, 0.20f, ahead, 1f) with { Opponent = 0.9f }),
            ("CatchToeTapLeft", Ball(0.4f, 1.30f, 0.30f, ahead, 5f) with { Sideline = 0.6f, SidelineLeft = true }),
            ("CatchDive", Ball(0f, 0.80f, 1.30f, ahead, 6f) with { Stretch = 0.5f }),
            ("CatchDiveSideLeft", Ball(1.1f, 0.80f, 0.40f, ahead, 6f) with { Stretch = 0.5f }),
            ("CatchReachMiss", Ball(0f, 1.30f, 1.40f, ahead, 6f)),
            ("CatchBehindMissLeft", Ball(0.6f, 1.30f, -1.10f, ahead, 6f))
        ];
        foreach ((string clip, CatchFacts facts) in cases)
        {
            string chosen = CatchSelection.Receive(facts).Clip;
            Require(chosen == clip, $"A ball at {facts.Ball} coming {facts.Incoming} at {facts.Speed} m/s asks for {clip}, not {chosen}.");
            Vector3 flip = new(-1, 1, 1);
            string other = CatchSelection.Receive(facts with
            {
                Ball = facts.Ball * flip,
                Incoming = facts.Incoming * flip,
                SidelineLeft = !facts.SidelineLeft
            }).Clip;
            // Dead ahead there is no side to change.
            string mirrored = clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip;
            Require(other == mirrored, $"The mirror image of {clip} is {mirrored}, not {other}.");
            Require(ContactAnimationPlan.AllClips.Contains(chosen) && ContactAnimationPlan.AllClips.Contains(other), "Both are in the library.");
        }

        Require(CatchSelection.Defend(Ball(0.2f, 0.60f, 0.30f, ahead, 4f), first: false).Clip == "BreakupLowLeft" &&
            CatchSelection.Defend(Ball(0.2f, 1.40f, 0.30f, chasing, 6f), first: false).Clip == "BreakupTrailLeft" &&
            CatchSelection.Defend(Ball(0f, 2.30f, 0.30f, ahead, 2f), first: false).Clip == ContactAnimationPlan.PassBreakup &&
            CatchSelection.Defend(Ball(0f, 1.30f, 0.30f, ahead, 4f), first: true).Clip == "CatchChest",
            "A defender goes down, across, up or for the interception with the ball.");
        Require(CatchSelection.Drop(1.9f, hit: false) == "CatchDropHigh" && CatchSelection.Drop(0.6f, hit: false) == "CatchDropLow" &&
            CatchSelection.Drop(1.3f, hit: false) == "CatchDropChest" && CatchSelection.Drop(1.3f, hit: true) == "CatchDislodged",
            "A lost ball is lost where it was.");

        static CatchFacts Ball(float x, float y, float z, Vector3 incoming, float speed) =>
            new(new Vector3(x, y, z), incoming, speed, Sideline: 20f, SidelineLeft: false, Opponent: 5f, Stretch: null, Roll: 0.7f);
    }

    /// <summary>Two men and one ball: the pair follows where they are to each other, mirrors, and shares its moment.</summary>
    private static void CheckContests()
    {
        CatchPlan chest = Alone("CatchChest"), jump = Alone("CatchJump") with { FullBody = true };
        (ContestKind Kind, CatchPlan Alone, Vector3 Other, float Turn, float Ball)[] cases =
        [
            (ContestKind.Side, chest, new(0.70f, 0f, 0f), 0f, 1.4f),
            (ContestKind.Over, chest, new(0.10f, 0f, 0.80f), 0f, 1.4f),
            (ContestKind.Rear, chest, new(0.10f, 0f, -0.66f), 0f, 1.4f),
            (ContestKind.Front, chest, new(0.26f, 0f, 0.90f), 3f, 1.4f),
            (ContestKind.BackShoulder, Alone("CatchBackShoulder"), new(0.10f, 0f, 0.85f), 0f, 1.3f),
            (ContestKind.Sideline, Alone("CatchToeTap") with { FullBody = true }, new(0.72f, 0f, 0f), 0f, 1.3f),
            (ContestKind.High, jump, new(0.10f, 0f, 0.80f), 0f, 2.4f),
            (ContestKind.Midair, jump, new(0.70f, 0f, 0.10f), 0f, 2.4f)
        ];
        foreach ((ContestKind kind, CatchPlan alone, Vector3 other, float turn, float ball) in cases)
        {
            var facts = new CatchFacts(new Vector3(0f, ball, 0.3f), new Vector3(0, 0, -15), 5f, 20f, false, 0.8f, null, 0.7f);
            ContestPlan plan = Pair(alone, other, turn);
            bool sided = kind is ContestKind.BackShoulder or ContestKind.Sideline;
            ContestPlan mirror = Pair(sided ? alone with { Clip = alone.Clip + "Left" } : alone, other * new Vector3(-1, 1, 1), -turn);
            Require(plan.Kind == kind && !plan.Left && mirror.Kind == kind && mirror.Left, $"A man at {other} makes it {kind}, not {plan.Kind} and {mirror.Kind}.");
            Require(mirror.Defender.Clip == plan.Defender.Clip + "Left" && mirror.Defender.Left == plan.Defender.Right, $"The {kind} pair mirrors.");
            foreach (string clip in new[] { plan.Receiver.Clip, plan.Defender.Clip, mirror.Defender.Clip, CatchContest.Lost(plan), CatchContest.Beaten(plan),
                CatchContest.Pick(plan).Clip, CatchContest.Brace(plan.Left).Clip })
            {
                Require(ContactAnimationPlan.AllClips.Contains(clip), $"{clip} is in the library.");
            }

            Require(sided || kind == ContestKind.Sideline || MathF.Abs(plan.Receiver.Contact - plan.Defender.Contact) < 0.001f, $"Both halves of {kind} reach the ball together.");

            ContestPlan Pair(CatchPlan his, Vector3 where, float way) => CatchContest.Choose(facts, his, where, way, Vector3.Zero)
                ?? throw new InvalidOperationException($"A man at {where} contests a {his.Clip}.");
        }

        var open = new CatchFacts(new Vector3(0f, 1.4f, 0.3f), new Vector3(0, 0, -15), 5f, 20f, false, 5f, null, 0.7f);
        Require(CatchContest.Choose(open, chest, new Vector3(2f, 0f, 0f), 0f, Vector3.Zero) is null &&
            CatchContest.Choose(open, Alone("CatchDive"), new Vector3(0.7f, 0f, 0f), 0f, Vector3.Zero) is null, "Nobody contests a ball he cannot get to.");

        static CatchPlan Alone(string clip) => new(clip, 20f / 60f, false, true, true, default);
    }

    /// <summary>One man alone in a play that stands still, running what he is told to.</summary>
    private static void CheckAccents(TackleLab lab)
    {
        foreach (int side in new[] { 1, -1 })
        {
            string left = side > 0 ? "Left" : string.Empty;
            // Speed is kept through each of these, so only the depth of the turn tells them apart.
            Expect("CutPlant" + left, Turn(side, 45, 5f));
            Expect("CutSharp" + left, Turn(side, 80, 5f));
            Expect("CutReturn" + left, Turn(side, 150, 4f));
        }

        Require(Drawn(static tick => (6f - 8f * MathF.Max(0f, tick / 60f - 0.8f), 0f)).Any(static clip =>
            clip?.StartsWith("StopSink", StringComparison.Ordinal) == true), "He sits into a hard stop.");
        Require(Drawn(static tick => (5f, 0f)).All(static clip => clip is null || !clip.StartsWith("Cut", StringComparison.Ordinal)),
            "A man who runs straight on does not cut.");
        Require(Drawn(static tick => (MathF.Min(6f, 7f * MathF.Max(0f, tick / 60f - 0.8f)), 0f)).Any(static clip =>
            clip?.StartsWith("RunRelease", StringComparison.Ordinal) == true || clip?.StartsWith("BreakForward", StringComparison.Ordinal) == true), "A start from a stand is driven off.");

        // Positive degrees to his left at 3.2 rad/s, which is what the simulation gives a cutting back.
        static Func<int, (float, float)> Turn(int side, float degrees, float speed) => tick =>
            (speed, side * MathF.Min(Mathf.DegToRad(degrees), MathF.Max(0f, tick / 60f - 0.8f) * 3.2f));

        void Expect(string clip, Func<int, (float Speed, float Angle)> run)
        {
            string?[] drawn = Drawn(run);
            Require(drawn.LastOrDefault(static name => name is not null && name.StartsWith("Cut", StringComparison.Ordinal)) == clip,
                $"The turn asks for {clip}; he drew {string.Join(' ', drawn.Where(static name => name is not null).Distinct())}.");
            Require(drawn[^1] is null, $"{clip} hands the body back to the run: {string.Join(' ', drawn.Select(static (name, i) => (name, i)).Where(x => x.i == 0 || x.name != drawn[x.i - 1]).Select(static x => $"{x.i}:{x.name}"))}.");
        }

        string?[] Drawn(Func<int, (float Speed, float Angle)> run)
        {
            TackleLabTape still = TackleLab.WholePlayForCheck(Seeds[0]);
            // A receiver: linemen have their own footwork.
            PlayerId who = still.Profiles.First(static profile => profile.Value.Role.StartsWith("WR", StringComparison.Ordinal)).Key;
            var steps = new List<StepResult>();
            PlayerSnapshot at = still.Initial.Players[(int)who.Value - 1];
            for (int tick = 1; tick <= 170; tick++)
            {
                (float speed, float angle) = run(tick);
                speed = MathF.Max(0f, speed);
                // Past the snap window: the first strides out of a stance are somebody else's.
                var velocity = new System.Numerics.Vector3(speed * MathF.Cos(angle), speed * MathF.Sin(angle), 0f);
                at = new PlayerSnapshot(at.EntityId, at.PlayerId, at.TeamId, at.PositionMeters + velocity / 60f, velocity, angle);
                steps.Add(new StepResult(new MatchSnapshot(still.Initial.MatchId, new SimulationTick(tick + 60),
                    [.. still.Initial.Players.Select(player => player.PlayerId == who ? at : player)], still.Initial.Passing,
                    still.Initial.Contact, still.Initial.Intelligence), [], []));
            }

            lab.Load(still.With(steps));
            var drawn = new string?[steps.Count];
            for (int i = 0; i < drawn.Length; i++)
            {
                lab.AdvanceUndrawn();
                drawn[i] = lab.View.Actors[who].LayerClip;
            }

            return drawn;
        }
    }

    private static void CheckPlays(TackleLab lab)
    {
        ClipTelemetry.Enable();
        try
        {
            int caught = 0;
            foreach (int seed in Seeds)
            {
                TackleLabTape tape = TackleLab.WholePlayForCheck(seed);
                lab.Load(tape);
                for (int i = 0; i < tape.Steps.Count + 40; i++)
                {
                    int played = lab.StepsPlayed;
                    lab.AdvanceUndrawn();
                    if (lab.StepsPlayed > played && tape.Steps[played].Events.FirstOrDefault(static e =>
                        e.Kind is SimulationEventKind.CatchCompleted or SimulationEventKind.Interception) is { } catches)
                    {
                        ContactActor hands = lab.View.Actors[catches.PlayerId];
                        string body = $"{hands.PlayingClip}+{hands.LayerClip}";
                        Require(body.Contains("Catch", StringComparison.Ordinal) || body.Contains("BreakupThrough", StringComparison.Ordinal) ||
                            body.Contains("ContestPick", StringComparison.Ordinal),
                            $"P{catches.PlayerId.Value} has his hands on the ball when it is his in play {seed}, not {body}.");
                        caught++;
                    }

                    foreach (ContactActor actor in lab.View.Actors.Values)
                    {
                        Require(actor.Root.Transform.IsFinite() && actor.ContactVisualTransform.IsFinite(),
                            $"P{actor.PlayerId.Value} left the field of numbers in play {seed}, frame {i}.");
                    }
                }
            }

            Require(caught >= 4, $"The plays include three completions and an interception, not {caught}.");
            var first = new SortedDictionary<string, int>(ClipTelemetry.Starts.ToDictionary(), StringComparer.Ordinal);
            string[] missing = [.. Families.Where(family => !first.Keys.Any(clip => clip.StartsWith(family, StringComparison.Ordinal)))];
            Require(missing.Length == 0, $"Ordinary plays reach every family of clips, but not {string.Join(' ', missing)}.");
            Require(first.Keys.All(static clip => ContactAnimationPlan.AllClips.Contains(clip) || LocomotionPlayback.IsLocomotion(clip) ||
                clip is "Idle" or "PreSnap" or "Dropback" || clip.StartsWith("Throw", StringComparison.Ordinal)),
                $"Everything started is a clip there is: {string.Join(' ', first.Keys.Where(static clip => !ContactAnimationPlan.AllClips.Contains(clip)))}.");

            ClipTelemetry.Enable();
            foreach (int seed in Seeds)
            {
                TackleLabTape tape = TackleLab.WholePlayForCheck(seed);
                lab.Load(tape);
                for (int i = 0; i < tape.Steps.Count + 40; i++)
                {
                    lab.AdvanceUndrawn();
                }
            }

            Require(first.SequenceEqual(new SortedDictionary<string, int>(ClipTelemetry.Starts.ToDictionary(), StringComparer.Ordinal)),
                "The same plays are presented with the same clips every time.");
            GD.Print($"OPENGRIDIRON_MOTION_PLAYS plays={Seeds.Length} catches={caught} clips={first.Count} starts={first.Values.Sum()}");
        }
        finally
        {
            ClipTelemetry.Disable();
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

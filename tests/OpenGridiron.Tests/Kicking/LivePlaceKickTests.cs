// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

/// <summary>Live field goals and extra points (#42) and missed field-goal spots (#43).</summary>
public sealed class LivePlaceKickTests(ITestOutputHelper output)
{
    private static readonly TeamCatalog Teams = TeamCatalog.LoadDefaultTeams();
    private static readonly TeamDefinition Home = Teams.Get("ironworks-forge");
    private static readonly TeamDefinition Away = Teams.Get("harbor-sentinels");
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;
    private static readonly PlayDefinition BlockPlay = SpecialTeamsPlaybooks.Load(
            Path.Combine(ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays"))
        .Single(static play => play.Id == "field-goal-block");
    private static readonly float Yard = ScrimmageSpots.Yard;
    private const int LaunchTick = 78;

    [Fact]
    public void FieldGoalSnapsHoldsAndKicksOnTheOperationClock()
    {
        Assert.Equal(LaunchTick, LiveKickPlay.ScheduledStrikeTick(KickKind.FieldGoal));
        Assert.Equal(LaunchTick, LiveKickPlay.ScheduledStrikeTick(KickKind.ExtraPoint));
        KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 20, seed: 4201);
        using var play = new LiveKickPlay(start);
        Assert.Equal(KickKind.FieldGoal, play.Snapshot.Kind);
        Assert.Equal(22, play.Snapshot.Players.Players.Count);
        Assert.Equal(start.LineOfScrimmageX, play.Snapshot.Ball.PositionMeters.X, 3);

        for (int tick = 1; tick < LaunchTick; tick++)
        {
            play.Advance();
            play.Snapshot.Validate();
            Assert.Equal(KickLivePhase.Setup, play.Snapshot.Phase);
            if (tick == 20)
            {
                Assert.Equal(start.KickSpotX, play.Snapshot.Ball.PositionMeters.X, 2);
                Assert.InRange(play.Snapshot.Ball.PositionMeters.Z, 0.4f, 0.7f);
            }
        }

        Assert.Equal(start.KickSpotX, play.Snapshot.Ball.PositionMeters.X, 2);
        Assert.True(play.Snapshot.Ball.PositionMeters.Z < 0.3f, "The holder must have the ball down before the kick.");
        play.Advance();
        Assert.Equal(KickLivePhase.Flight, play.Snapshot.Phase);
        Assert.True(play.Snapshot.Ball.InFlight);

        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        Assert.Equal(KickKind.FieldGoal, outcome.Kind);
        Assert.Equal(KickKind.FieldGoal, play.Snapshot.Kind);
        Assert.Equal(KickResultKind.Good, outcome.ResultKind);
        Assert.NotNull(outcome.GoalpostCrossingYMeters);
        Assert.Equal((float)FieldDimensions.Reference.EndLineXMeters, outcome.FinalSpotXMeters, 3);
        output.WriteLine($"37-yard live field goal outcome={outcome}");
    }

    [Theory]
    [InlineData(KickKind.FieldGoal, 20, 1)]
    [InlineData(KickKind.FieldGoal, 20, -1)]
    [InlineData(KickKind.ExtraPoint, 15, 1)]
    [InlineData(KickKind.ExtraPoint, 15, -1)]
    public void GoodPlaceKickEndsAtTheCrossbarWhileTheBallIsAirborne(KickKind kind, float yardLine, int sign)
    {
        KickLiveStart start = PlaceStart(kind, yardLine, seed: 4201);
        using var play = new LiveKickPlay(start with
        {
            KickingAttackSign = sign,
            KickSpotX = start.KickSpotX * sign,
            LineOfScrimmageX = start.LineOfScrimmageX * sign
        });
        float plane = (float)FieldDimensions.Reference.EndLineXMeters;
        KickLiveSnapshot previous = play.Snapshot;
        long elapsed = 0;
        while (!play.Complete && play.Snapshot.ElapsedTicks < 900)
        {
            previous = play.Snapshot;
            long started = Stopwatch.GetTimestamp();
            play.Advance();
            elapsed = Stopwatch.GetTimestamp() - started;
            if (!play.Complete)
            {
                Assert.True(play.Snapshot.Ball.PositionMeters.X * sign < plane);
            }
        }

        KickLiveSnapshot dead = play.Snapshot;
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(dead.Outcome);
        Assert.Equal(KickLivePhase.Dead, dead.Phase);
        Assert.Equal(KickResultKind.Good, outcome.ResultKind);
        Assert.True(previous.Ball.InFlight);
        Assert.Equal(previous.ElapsedTicks + 1, dead.ElapsedTicks);
        Assert.False(dead.Ball.InFlight);
        Assert.Equal(plane * sign, dead.Ball.PositionMeters.X);
        Assert.Equal(outcome.GoalpostCrossingYMeters, dead.Ball.PositionMeters.Y);
        Assert.Equal(outcome.GoalpostCrossingZMeters, dead.Ball.PositionMeters.Z);
        Assert.True(dead.Ball.PositionMeters.Z > Rules.CrossbarHeightMeters);
        Assert.True(outcome.LandingSpotMeters.X * sign > plane + 1);
        Assert.True(outcome.HangTimeSeconds > (dead.ElapsedTicks - LaunchTick) / 60f + 0.1f);
        output.WriteLine($"{kind} sign={sign} crossing_tick={dead.ElapsedTicks} height_m={dead.Ball.PositionMeters.Z:F2} " +
            $"landing_x_m={outcome.LandingSpotMeters.X:F2} scored_tick_us={Stopwatch.GetElapsedTime(0, elapsed).TotalMicroseconds:F1}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void RightFootedKickerPlantsLeftOfTheSpotOppositeTheHolderInBothDirections(int sign)
    {
        KickLiveStart original = PlaceStart(KickKind.FieldGoal, opponentYardLine: 20, seed: 4201);
        using var play = new LiveKickPlay(original with
        {
            KickingAttackSign = sign,
            KickSpotX = original.KickSpotX * sign,
            LineOfScrimmageX = original.LineOfScrimmageX * sign
        });
        PlayerSnapshot[] unit = [.. play.Snapshot.Players.Players.Where(player => player.TeamId == new TeamId(1))
            .OrderBy(player => player.PositionMeters.X * sign)];
        PlayerId kicker = unit[0].PlayerId;
        PlayerId holder = unit[1].PlayerId;
        for (int tick = 1; tick < LaunchTick; tick++)
        {
            play.Advance();
        }

        Vector3 ball = play.Snapshot.Ball.PositionMeters;
        PlayerSnapshot kickerPose = play.Snapshot.Players.Players.Single(player => player.PlayerId == kicker);
        PlayerSnapshot holderPose = play.Snapshot.Players.Players.Single(player => player.PlayerId == holder);
        // Lateral is measured toward the kicking unit's left: +Y when kicking toward +X.
        float kickerLeft = (kickerPose.PositionMeters.Y - ball.Y) * sign;
        float holderLeft = (holderPose.PositionMeters.Y - ball.Y) * sign;
        float kickerBehind = (ball.X - kickerPose.PositionMeters.X) * sign;
        Assert.InRange(kickerLeft, 0.25f, 0.6f);
        Assert.InRange(holderLeft, -0.85f, -0.55f);
        Assert.InRange(kickerBehind, 0.2f, 0.8f);
        Assert.True(Math.Cos(kickerPose.HeadingRadians) * sign > 0.7,
            $"The kicker must approach toward the goal, heading={kickerPose.HeadingRadians:0.00} direction={sign}.");
    }

    [Fact]
    public void PlaceKickReplaysIdentically()
    {
        foreach (KickKind kind in new[] { KickKind.FieldGoal, KickKind.ExtraPoint })
        {
            KickLiveStart start = PlaceStart(kind, kind == KickKind.ExtraPoint ? 15 : 37, seed: 77);
            using var first = new LiveKickPlay(start);
            using var second = new LiveKickPlay(start);
            for (int tick = 0; tick < 900 && !first.Complete; tick++)
            {
                first.Advance();
                second.Advance();
                first.Snapshot.Validate();
                Assert.Equal(Hash(first.Snapshot), Hash(second.Snapshot));
            }

            Assert.True(first.Complete);
            Assert.Equal(first.Outcome, second.Outcome);
        }
    }

    [Fact]
    public void BlockUnitExecutesTheSelectedRushAndContainAssignments()
    {
        KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 25, seed: 4202);
        using var play = new LiveKickPlay(start);
        PlayerSnapshot[] initial = [.. play.Snapshot.Players.Players];
        PlayerSnapshot[] rushers = [.. initial.Where(player => player.TeamId == new TeamId(2) &&
            player.PositionMeters.X - start.LineOfScrimmageX < 3f)];
        PlayerSnapshot[] contain = [.. initial.Where(player => player.TeamId == new TeamId(2) &&
            player.PositionMeters.X - start.LineOfScrimmageX is >= 3f and < 6f)];
        Assert.Equal(9, rushers.Length);
        Assert.Single(contain);
        Assert.All(initial.Where(player => player.TeamId == new TeamId(2)),
            player => Assert.True(player.PositionMeters.X - start.LineOfScrimmageX >= 0.65f,
                "Every defender must align on its side of the neutral zone."));

        var engagements = new HashSet<(PlayerId, PlayerId)>();
        for (int tick = 1; tick < LaunchTick; tick++)
        {
            play.Advance();
            foreach (EngagementSnapshot engagement in play.Snapshot.Players.Contact?.Engagements ?? [])
            {
                engagements.Add((engagement.Blocker, engagement.Defender));
            }
        }

        PlayerSnapshot Now(PlayerSnapshot player) =>
            play.Snapshot.Players.Players.Single(current => current.PlayerId == player.PlayerId);
        float[] advance = [.. rushers.Select(player => player.PositionMeters.X - Now(player).PositionMeters.X)];
        output.WriteLine($"rusher advance at the kick: {string.Join(", ", advance.Select(a => a.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))}; " +
            $"engagements={engagements.Count}");
        Assert.True(advance.Count(a => a >= 0.75f) >= 5, "The rush must attack the kick spot.");
        Assert.True(advance.Average() >= 0.5f);
        Assert.True(engagements.Count >= 3, "The protection must meet the rush.");
        Assert.All(contain, player =>
            Assert.True(Vector3.Distance(player.PositionMeters, Now(player).PositionMeters) < 1.5f,
                "Contain defenders hold their landmark until the kick."));
        Assert.All(engagements, pair => Assert.Contains(rushers, rusher => rusher.PlayerId == pair.Item2));

        // A different selected call changes the defense: an all-contain look sends nobody at the kick.
        using var safe = new LiveKickPlay(start with { BlockPlay = CustomBlock(rush: [], contain: AllContain()) });
        PlayerSnapshot[] safeInitial = [.. safe.Snapshot.Players.Players.Where(player => player.TeamId == new TeamId(2))];
        for (int tick = 1; tick < LaunchTick; tick++)
        {
            safe.Advance();
        }

        Assert.All(safeInitial, player => Assert.True(
            player.PositionMeters.X - safe.Snapshot.Players.Players.Single(now => now.PlayerId == player.PlayerId)
                .PositionMeters.X < 0.5f));
        AdvanceUntilComplete(safe, 900);
        Assert.NotEqual(KickResultKind.Blocked, safe.Outcome!.ResultKind);
    }

    [Fact]
    public void SelectedCallChoosesTheBlockOrSafeLook()
    {
        string plays = Path.Combine(ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays");
        PlayDefinition safePlay = SpecialTeamsPlaybooks.Load(plays).Single(static play => play.Id == "field-goal-safe");
        var resolver = new SpecialTeamsResolver(Rules, placeKickBlockPlay: BlockPlay, placeKickSafePlay: safePlay);
        PlayDefinition Defense(string id) => PlaybookLoader.LoadFile(Path.Combine(plays, id + ".defense.json"));
        Assert.Same(BlockPlay, resolver.PlaceKickDefense(null));
        Assert.Same(BlockPlay, resolver.PlaceKickDefense(Defense("cover1-blitz")));
        Assert.Same(BlockPlay, resolver.PlaceKickDefense(Defense("goal-line-bear")));
        Assert.Same(safePlay, resolver.PlaceKickDefense(Defense("cover3")));
        Assert.Same(safePlay, resolver.PlaceKickDefense(Defense("cover4-prevent")));

        // The safe look rushes five, keeps edge and flat contain and a deep returner.
        KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 30, seed: 4204, block: safePlay);
        using var play = new LiveKickPlay(start);
        PlayerSnapshot[] defense = [.. play.Snapshot.Players.Players.Where(player => player.TeamId == new TeamId(2))];
        Assert.Equal(5, defense.Count(player => player.PositionMeters.X - start.LineOfScrimmageX < 1.4f));
        Assert.Single(defense, player => player.PositionMeters.X - start.LineOfScrimmageX > 20f);
        AdvanceUntilComplete(play, 900);
        Assert.Equal(KickResultKind.Good, play.Outcome!.ResultKind);
    }

    [Fact]
    public void KickingSideHumanSteersAProtectorNotASpecialist()
    {
        using var play = new LiveKickPlay(PlaceStart(KickKind.FieldGoal, opponentYardLine: 20, seed: 4205));
        PlayerId protector = Assert.IsType<PlayerId>(play.DefaultKickingControl);
        Assert.True(play.SetControlled(protector));
        PlayerSnapshot start = play.Snapshot.Players.Players.Single(player => player.PlayerId == protector);
        Assert.Equal(new TeamId(1), start.TeamId);
        Assert.True(MathF.Abs(start.PositionMeters.X - ScrimmageSpots.WorldX(80, 1)) < 1.5f,
            "The default kicking-side control is a protector on the line.");
        for (int tick = 0; tick < 30; tick++)
        {
            play.Submit(protector, new MoveIntent(0, 1, Sprint: false), default);
            play.Advance();
        }

        PlayerSnapshot moved = play.Snapshot.Players.Players.Single(player => player.PlayerId == protector);
        Assert.True(moved.PositionMeters.Y - start.PositionMeters.Y > 0.5f);
        AdvanceUntilComplete(play, 900);
    }

    [Fact]
    public void UserRushBlocksOnlyWithAWellTimedJump()
    {
        TeamDefinition slowKicking = TuneTeam(Home, fast: false);
        TeamDefinition fastReceiving = TuneTeam(Away, fast: true);
        PlayDefinition loneRusher = CustomBlock(
            rush: [new Vector2(0.9f, 7f)],
            contain: [.. AllContain().Take(10)]);
        KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 20, seed: 4203,
            kicking: slowKicking, receiving: fastReceiving, block: loneRusher);

        // The launch is fixed at construction, so a dry run reveals where the ball clears a standing
        // rusher's hands. The rusher stands a little beyond that point, so the ball is already above their reach
        // everywhere within arm's length unless they jump.
        Vector2 target = FindReachPoint(start, height: 2.65f, beyondMeters: 0.8f);
        output.WriteLine($"reach point={target} hold={start.KickSpotX:F2} los={start.LineOfScrimmageX:F2}");
        Assert.InRange(target.X - start.KickSpotX, 2.5f, 6f);

        (KickOutcomeSnapshot noJump, float noJumpMiss, int passTick) = RunUserRush(start, target, jumpTick: null);
        output.WriteLine($"no jump: {noJump.ResultKind} distance={noJumpMiss:F2} passTick={passTick}");
        Assert.True(noJumpMiss < 0.5f, $"The rusher must reach the point before the kick ({noJumpMiss:F2} m).");
        Assert.NotEqual(KickResultKind.Blocked, noJump.ResultKind);

        (KickOutcomeSnapshot timed, float timedMiss, _) = RunUserRush(start, target, jumpTick: LaunchTick - 12);
        output.WriteLine($"timed jump: {timed.ResultKind} distance={timedMiss:F2}");
        Assert.Equal(KickResultKind.Blocked, timed.ResultKind);
        Assert.Equal(0, timed.MaxHeightMeters);

        (KickOutcomeSnapshot late, _, _) = RunUserRush(start, target, jumpTick: passTick + 3);
        output.WriteLine($"late jump: {late.ResultKind}");
        Assert.NotEqual(KickResultKind.Blocked, late.ResultKind);

        (KickOutcomeSnapshot early, _, _) = RunUserRush(start, target, jumpTick: LaunchTick - 45);
        output.WriteLine($"early jump: {early.ResultKind}");
        Assert.NotEqual(KickResultKind.Blocked, early.ResultKind);
    }

    [Fact]
    public void AiRushRarelyBlocksAnOrdinaryKickButBeatsWeakProtection()
    {
        int blocked = 0;
        int good = 0;
        const int attempts = 60;
        for (ulong seed = 1; seed <= attempts; seed++)
        {
            using var play = new LiveKickPlay(PlaceStart(KickKind.FieldGoal, opponentYardLine: 20, seed: seed));
            AdvanceUntilComplete(play, 900);
            blocked += play.Outcome!.ResultKind == KickResultKind.Blocked ? 1 : 0;
            good += play.Outcome.ResultKind == KickResultKind.Good ? 1 : 0;
        }

        output.WriteLine($"37-yard attempts={attempts} good={good} blocked={blocked}");
        Assert.InRange(blocked, 0, attempts / 12);
        Assert.True(good >= attempts * 0.7, $"Only {good} of {attempts} 37-yard kicks were good.");

        int weakBlocked = 0;
        for (ulong seed = 1; seed <= 10; seed++)
        {
            using var play = new LiveKickPlay(PlaceStart(KickKind.FieldGoal, opponentYardLine: 20, seed: seed,
                kicking: TuneTeam(Home, fast: false), receiving: TuneTeam(Away, fast: true)));
            AdvanceUntilComplete(play, 900);
            weakBlocked += play.Outcome!.ResultKind == KickResultKind.Blocked ? 1 : 0;
        }

        output.WriteLine($"fast rush vs weak protection blocked={weakBlocked}/10");
        Assert.True(weakBlocked >= 5);
    }

    [Fact]
    public void ExtraPointEndsTheTryAndIsNeverReturned()
    {
        var results = new HashSet<KickResultKind>();
        for (ulong seed = 1; seed <= 20; seed++)
        {
            using var play = new LiveKickPlay(PlaceStart(KickKind.ExtraPoint, opponentYardLine: 15, seed: seed,
                power: 0.88f, elevation: 0.68f));
            AdvanceUntilComplete(play, 900);
            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
            Assert.Equal(KickKind.ExtraPoint, outcome.Kind);
            Assert.NotEqual(KickResultKind.Returned, outcome.ResultKind);
            Assert.Null(play.Snapshot.Ball.Carrier);
            results.Add(outcome.ResultKind);
        }

        Assert.Contains(KickResultKind.Good, results);

        // A blocked try is dead at once.
        using var blocked = new LiveKickPlay(PlaceStart(KickKind.ExtraPoint, opponentYardLine: 15, seed: 3,
            kicking: TuneTeam(Home, fast: false), receiving: TuneTeam(Away, fast: true)));
        AdvanceUntilComplete(blocked, 900);
        Assert.Equal(KickResultKind.Blocked, blocked.Outcome!.ResultKind);
        Assert.True(blocked.Snapshot.ElapsedTicks < LaunchTick + 30);
    }

    [Fact]
    public void LongWideMissGoesToTheDefenseAtTheSpotOfTheKick()
    {
        // From the opponent 37 the holder kneels at the 44: a miss gives the defense the ball there,
        // even when the ball ends in or beyond the end zone.
        KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 37, seed: 4301, power: 1f, aim: 0.12f);
        using var play = new LiveKickPlay(start);
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine($"long wide miss {outcome}");
        Assert.Contains(outcome.ResultKind, new[] { KickResultKind.MissedWideLeft, KickResultKind.MissedWideRight });
        Assert.Equal(ScrimmageSpots.WorldX(56, 1), start.KickSpotX, 3);
        Assert.Equal(start.KickSpotX, outcome.FinalSpotXMeters, 3);
        Assert.True(outcome.LandingSpotMeters.X >= ScrimmageSpots.Goal, "The miss should end in or beyond the end zone.");
    }

    [Fact]
    public void CloseMissGoesToTheDefenseAtItsTwenty()
    {
        KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 8, seed: 4302, aim: 0.40f);
        using var play = new LiveKickPlay(start);
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine($"close miss {outcome}");
        Assert.NotEqual(KickResultKind.Good, outcome.ResultKind);
        Assert.NotEqual(KickResultKind.Returned, outcome.ResultKind);
        Assert.Equal(ScrimmageSpots.WorldX(80, 1), outcome.FinalSpotXMeters, 3);
    }

    [Fact]
    public void ShortMissFieldedByTheDefenseIsLiveAndSpottedWhereTheReturnEnds()
    {
        int returned = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 37, seed: seed, power: 0.5f);
            using var play = new LiveKickPlay(start);
            bool sawReturn = false;
            for (int tick = 0; tick < 900 && !play.Complete; tick++)
            {
                play.Advance();
                sawReturn |= play.Snapshot.Phase == KickLivePhase.Return;
            }

            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
            output.WriteLine($"seed {seed}: {outcome.ResultKind} final={outcome.FinalSpotXMeters:F2}");
            Assert.NotEqual(KickResultKind.Good, outcome.ResultKind);
            if (outcome.ResultKind == KickResultKind.Blocked)
            {
                continue;
            }

            if (outcome.ResultKind != KickResultKind.Returned)
            {
                Assert.Equal(start.KickSpotX, outcome.FinalSpotXMeters, 3);
                continue;
            }

            returned++;
            Assert.True(sawReturn);
            Assert.NotEqual(start.KickSpotX, outcome.FinalSpotXMeters);
            Assert.NotEqual(0, outcome.ReturnYards);
            output.WriteLine($"seed {seed}: short miss returned {outcome.ReturnYards:F1} yd to x={outcome.FinalSpotXMeters:F2}");
        }

        Assert.True(returned > 0, "A short miss into the deep defender should be fielded and returned.");
    }

    [Fact]
    public void UntouchedShortMissIsDeadAtTheSpotOfTheKick()
    {
        // No deep defender and no rush: the ball lands short in the field of play and nobody on
        // the receiving team touches it.
        KickLiveStart start = PlaceStart(KickKind.FieldGoal, opponentYardLine: 37, seed: 4304, power: 0.5f,
            block: CustomBlock(rush: [], contain: AllContain()));
        using var play = new LiveKickPlay(start);
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine($"untouched short miss {outcome}");
        Assert.Equal(KickResultKind.Short, outcome.ResultKind);
        Assert.True(outcome.LandingSpotMeters.X < ScrimmageSpots.Goal);
        Assert.Equal(start.KickSpotX, outcome.FinalSpotXMeters, 3);
    }

    private static (KickOutcomeSnapshot Outcome, float DistanceAtKick, int PassTick) RunUserRush(
        KickLiveStart start, Vector2 target, int? jumpTick)
    {
        using var play = new LiveKickPlay(start);
        EntityId controlledEntity = play.Snapshot.ControlledPlayer!.Value;
        PlayerId rusher = play.Snapshot.Players.Players.Single(player => player.EntityId == controlledEntity).PlayerId;
        Assert.Equal(new TeamId(2), play.Snapshot.Players.Players.Single(player => player.PlayerId == rusher).TeamId);
        // Loop outside the wing, then come down the line at the reach point's depth.
        Vector2[] path = [new(target.X, 6.5f), target];
        int waypoint = 0;
        float distanceAtKick = float.NaN;
        int passTick = -1;
        for (int tick = 1; tick < 900 && !play.Complete; tick++)
        {
            PlayerSnapshot me = play.Snapshot.Players.Players.Single(player => player.PlayerId == rusher);
            var position = new Vector2(me.PositionMeters.X, me.PositionMeters.Y);
            if (waypoint < path.Length - 1 && Vector2.Distance(position, path[waypoint]) < 0.6f)
            {
                waypoint++;
            }

            Vector2 offset = path[waypoint] - position;
            float length = offset.Length();
            Vector2 direction = length < 0.08f ? Vector2.Zero : offset / length * Math.Clamp(length / 3f, 0, 1);
            ContactIntent contact = tick == jumpTick ? ContactIntent.Tackle() : default;
            play.Submit(rusher, new MoveIntent(direction.X, direction.Y, Sprint: false), contact);
            play.Advance();
            if (tick == LaunchTick)
            {
                distanceAtKick = Vector2.Distance(position, target);
            }

            if (passTick < 0 && play.Snapshot.Phase == KickLivePhase.Flight &&
                play.Snapshot.Ball.PositionMeters.X >= target.X)
            {
                passTick = tick;
            }
        }

        return (Assert.IsType<KickOutcomeSnapshot>(play.Outcome), distanceAtKick, passTick);
    }

    private static Vector2 FindReachPoint(KickLiveStart start, float height, float beyondMeters)
    {
        using var play = new LiveKickPlay(start);
        PlayerId rusher = play.Snapshot.Players.Players
            .Single(player => player.EntityId == play.Snapshot.ControlledPlayer!.Value).PlayerId;
        Vector3 previous = default;
        for (int tick = 0; tick < 400 && !play.Complete; tick++)
        {
            // Hold the lone rusher in a stance so the dry run is never blocked.
            play.Submit(rusher, default, default);
            play.Advance();
            if (play.Snapshot.Phase != KickLivePhase.Flight || !play.Snapshot.Ball.InFlight)
            {
                previous = play.Snapshot.Ball.PositionMeters;
                continue;
            }

            Vector3 ball = play.Snapshot.Ball.PositionMeters;
            if (ball.Z >= height)
            {
                float fraction = Math.Clamp((height - previous.Z) / (ball.Z - previous.Z), 0, 1);
                Vector3 point = Vector3.Lerp(previous, ball, fraction);
                Vector2 heading = Vector2.Normalize(new Vector2(ball.X - previous.X, ball.Y - previous.Y));
                return new Vector2(point.X, point.Y) + heading * beyondMeters;
            }

            previous = ball;
        }

        throw new InvalidOperationException("The dry-run kick never reached the reach height.");
    }

    internal static KickLiveStart PlaceStart(KickKind kind, float opponentYardLine, ulong seed, float power = 0.9f,
        float aim = 0, float elevation = 0.56f, TeamDefinition? kicking = null, TeamDefinition? receiving = null,
        PlayDefinition? block = null)
    {
        float line = ScrimmageSpots.WorldX(100 - opponentYardLine, 1);
        float hold = line - 7 * Yard;
        return new KickLiveStart(new MatchId(1), kind, TeamSide.Home, kicking ?? Home, receiving ?? Away, 1,
            hold, line, new KickIntent(kind, power, aim, elevation), Rules, seed, 1000, block ?? BlockPlay);
    }

    private static Vector2[] AllContain() =>
    [
        new(8f, -22f), new(8f, 22f), new(9f, -18f), new(9f, 18f), new(10f, -24f), new(10f, 24f),
        new(11f, -20f), new(11f, 20f), new(12f, -23f), new(12f, 23f), new(13f, -21f)
    ];

    private static PlayDefinition CustomBlock(Vector2[] rush, Vector2[] contain)
    {
        var slots = ImmutableArray.CreateBuilder<PlaySlot>();
        var assignments = ImmutableArray.CreateBuilder<PlayAssignment>();
        int slot = 0;
        foreach (Vector2 alignment in rush)
        {
            slots.Add(new PlaySlot(slot, PositionRole.End, alignment, false));
            assignments.Add(new PlayAssignment(slot++, AssignmentKind.Rush));
        }

        foreach (Vector2 alignment in contain.Take(11 - rush.Length))
        {
            slots.Add(new PlaySlot(slot, PositionRole.Cornerback, alignment, false));
            assignments.Add(new PlayAssignment(slot++, AssignmentKind.Contain));
        }

        return new PlayDefinition("test-place-block", 1, "Test Place Block", false,
            slots.ToImmutable(), assignments.ToImmutable());
    }

    private static TeamDefinition TuneTeam(TeamDefinition team, bool fast)
    {
        ImmutableArray<RosterPlayerDefinition> roster = [.. team.Roster.Select(player => player with
        {
            Physical = fast
                ? new PlayerPhysicalProperties(88, 24f, 26f, 60f, 60f, 8f)
                : new PlayerPhysicalProperties(108, 3f, 3.5f, 2f, 2f, 2f),
            Contact = player.Contact with { BlockTechnique = 0.05f, Strength = 0.1f, ShedTechnique = 0.95f }
        })];
        return team with { Roster = roster };
    }

    private static void AdvanceUntilComplete(LiveKickPlay play, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks && !play.Complete; tick++)
        {
            play.Advance();
        }

        Assert.True(play.Complete, $"The live kick did not finish: phase={play.Snapshot.Phase}.");
    }

    private static string Hash(KickLiveSnapshot snapshot)
    {
        var hash = new HashCode();
        foreach (PlayerSnapshot player in snapshot.Players.Players)
        {
            hash.Add(player.PlayerId.Value);
            hash.Add(BitConverter.SingleToInt32Bits(player.PositionMeters.X));
            hash.Add(BitConverter.SingleToInt32Bits(player.PositionMeters.Y));
            hash.Add(BitConverter.SingleToInt32Bits(player.VelocityMetersPerSecond.X));
            hash.Add(BitConverter.SingleToInt32Bits(player.VelocityMetersPerSecond.Y));
        }

        hash.Add(BitConverter.SingleToInt32Bits(snapshot.Ball.PositionMeters.X));
        hash.Add(BitConverter.SingleToInt32Bits(snapshot.Ball.PositionMeters.Y));
        hash.Add(BitConverter.SingleToInt32Bits(snapshot.Ball.PositionMeters.Z));
        hash.Add(snapshot.Phase);
        return FormattableString.Invariant($"{hash.ToHashCode():X8}:{snapshot.ElapsedTicks}");
    }
}

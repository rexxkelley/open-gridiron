// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using OpenGridiron.Tests.Rules;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// #37 receiving-team return calls through the exhibition authority: admission, commit, live execution,
/// fair-catch spotting and rejection of wrong-team, wrong-phase and repeated calls.
/// </summary>
public sealed class ReturnCallIntegrationTests(ITestOutputHelper output)
{
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;
    private const int MaximumTicks = 4000;

    [Theory]
    [InlineData(ReturnVariant.Middle)]
    [InlineData(ReturnVariant.Left)]
    [InlineData(ReturnVariant.Right)]
    public void KickoffReturnCallIsCommittedAndExecuted(ReturnVariant call)
    {
        using ExhibitionMatch match = CreateMatch(seed: 3701ul + (ulong)call, fourthDown: false);
        var sequences = new long[2];
        AdvanceToOpeningKickoff(match, sequences);
        TeamSide kicking = match.Snapshot.KickingTeam!.Value;
        TeamSide receiving = Other(kicking);

        Assert.True(TrySubmit(match, sequences, receiving, ExhibitionCommandKind.ReturnCall, returnCall: call));
        match.AdvanceOneTick();
        Assert.Equal(call, match.Snapshot.ReturnCall);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.ReturnCall);

        Submit(match, sequences, kicking, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4));
        KickLiveSnapshot live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.Equal(call, live.ReturnCall);

        float returnStartY = float.NaN;
        float pathY = float.NaN;
        int returnTicks = 0;
        for (int tick = 0; tick < MaximumTicks; tick++)
        {
            if (match.Snapshot.KickLive is not { } current)
            {
                break;
            }

            if (current.Phase == KickLivePhase.Return && current.Ball.Carrier is { } carrier)
            {
                PlayerSnapshot runner = current.Players.Players.Single(player => player.EntityId == carrier);
                if (returnTicks == 0)
                {
                    returnStartY = runner.PositionMeters.Y;
                }

                returnTicks++;
                if (returnTicks == 60)
                {
                    pathY = runner.PositionMeters.Y;
                }
            }

            match.AdvanceOneTick();
        }

        KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(match.Snapshot.LastKick);
        Assert.Equal(KickKind.Kickoff, kick.Kind);
        Assert.True(returnTicks > 0, "The kickoff return call must execute a live return.");
        Assert.True(float.IsFinite(returnStartY) && float.IsFinite(pathY),
            "The return path must be observable after forty-five return ticks.");
        output.WriteLine(FormattableString.Invariant(
            $"{call} fieldedY={returnStartY:F2} pathY={pathY:F2} result={kick.ResultKind} spot={kick.FinalSpotXMeters:F2} ticks={returnTicks}"));
    }

    [Fact]
    public void KickoffReturnCallsBiasTheExecutedAuthorityPath()
    {
        var path = new Dictionary<ReturnVariant, float>();
        foreach (ReturnVariant call in new[] { ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right })
        {
            using ExhibitionMatch match = CreateMatch(seed: 3771, fourthDown: false);
            var sequences = new long[2];
            AdvanceToOpeningKickoff(match, sequences);
            TeamSide kicking = match.Snapshot.KickingTeam!.Value;
            // Normalize the lane to the kicking direction so the comparison is field-independent.
            int kickingDirection = -match.Snapshot.DownDistance.AttackSign;
            Submit(match, sequences, Other(kicking), ExhibitionCommandKind.ReturnCall, returnCall: call);
            Submit(match, sequences, kicking, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4));
            Assert.Equal(call, match.Snapshot.KickLive?.ReturnCall);

            float pathY = float.NaN;
            int returnTicks = 0;
            for (int tick = 0; tick < MaximumTicks; tick++)
            {
                if (match.Snapshot.KickLive is not { } current)
                {
                    break;
                }

                if (current.Phase == KickLivePhase.Return && current.Ball.Carrier is { } carrier)
                {
                    PlayerSnapshot runner = current.Players.Players.Single(player => player.EntityId == carrier);
                    returnTicks++;
                    if (returnTicks == 60)
                    {
                        pathY = runner.PositionMeters.Y;
                    }
                }

                match.AdvanceOneTick();
            }

            Assert.True(float.IsFinite(pathY), "The kickoff return path must be observable after sixty return ticks.");
            path[call] = pathY * kickingDirection;
            output.WriteLine(FormattableString.Invariant(
                $"{call} pathY={pathY:F2} normalized={path[call]:F2} direction={kickingDirection}"));
        }

        Assert.True(path[ReturnVariant.Left] + 0.5f < path[ReturnVariant.Middle],
            $"A left kickoff return must run left of middle: {path[ReturnVariant.Left]:F2} vs {path[ReturnVariant.Middle]:F2}.");
        Assert.True(path[ReturnVariant.Middle] + 0.5f < path[ReturnVariant.Right],
            $"A right kickoff return must run right of middle: {path[ReturnVariant.Middle]:F2} vs {path[ReturnVariant.Right]:F2}.");
    }

    [Fact]
    public void ReturnCallCommandShapeIsAdditiveAndWellFormed()
    {
        var command = new ExhibitionCommand(1, new MatchId(1), 1, new SimulationTick(1), TeamSide.Home,
            ExhibitionCommandKind.ReturnCall)
        {
            ReturnCall = ReturnVariant.Left
        };
        Assert.True(command.IsWellFormed());
        Assert.False((command with { ReturnCall = null }).IsWellFormed());
        Assert.False((command with { Kind = ExhibitionCommandKind.Snap }).IsWellFormed());
        Assert.False((command with { ReturnCall = (ReturnVariant)99 }).IsWellFormed());
        Assert.True((command with { ReturnCall = ReturnVariant.FairCatch }).IsWellFormed());
    }

    [Fact]
    public void KickoffReturnCall_TwinRunsCommitTheSameResult()
    {
        using ExhibitionMatch first = CreateMatch(seed: 3721, fourthDown: false);
        using ExhibitionMatch second = CreateMatch(seed: 3721, fourthDown: false);
        var firstSequences = new long[2];
        var secondSequences = new long[2];
        AdvanceToOpeningKickoff(first, firstSequences);
        AdvanceToOpeningKickoff(second, secondSequences);

        foreach (ExhibitionMatch match in new[] { first, second })
        {
            long[] sequences = ReferenceEquals(match, first) ? firstSequences : secondSequences;
            TeamSide kicking = match.Snapshot.KickingTeam!.Value;
            Submit(match, sequences, Other(kicking), ExhibitionCommandKind.ReturnCall,
                returnCall: ReturnVariant.Left);
            Submit(match, sequences, kicking, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4));
        }

        for (int tick = 0; tick < MaximumTicks; tick++)
        {
            Assert.Equal(first.Snapshot.StateHash, second.Snapshot.StateHash);
            if (first.Snapshot.KickLive is null)
            {
                break;
            }

            first.AdvanceOneTick();
            second.AdvanceOneTick();
        }

        Assert.Equal(first.Snapshot.LastKick, second.Snapshot.LastKick);
        Assert.Equal(first.Snapshot.LastRuling?.SpotMeters.X, second.Snapshot.LastRuling?.SpotMeters.X);
        output.WriteLine(FormattableString.Invariant(
            $"twin kickoff call result={first.Snapshot.LastKick?.ResultKind} spot={first.Snapshot.LastKick?.FinalSpotXMeters:F2}"));
    }

    [Fact]
    public void ReturnCallRejectsWrongTeamPhaseAndSecondCallWithoutMutatingState()
    {
        using ExhibitionMatch match = CreateMatch(seed: 3731, fourthDown: false);
        var sequences = new long[2];
        AdvanceToOpeningKickoff(match, sequences);
        TeamSide kicking = match.Snapshot.KickingTeam!.Value;
        TeamSide receiving = Other(kicking);

        string before = match.Snapshot.StateHash;
        Assert.False(TrySubmit(match, sequences, kicking, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.Middle));
        Assert.Equal(before, match.Snapshot.StateHash);
        Assert.False(TrySubmit(match, sequences, receiving, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.FairCatch));
        Assert.Equal(before, match.Snapshot.StateHash);

        // The rejected attempts did not consume the sequence; the same slot still admits the legal call.
        Assert.True(TrySubmit(match, sequences, receiving, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.Left, sequence: sequences[(int)receiving] + 1));
        match.AdvanceOneTick();
        Assert.Equal(ReturnVariant.Left, match.Snapshot.ReturnCall);

        before = match.Snapshot.StateHash;
        Assert.False(TrySubmit(match, sequences, receiving, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.Right));
        Assert.Equal(before, match.Snapshot.StateHash);
        Assert.Equal(ReturnVariant.Left, match.Snapshot.ReturnCall);

        Submit(match, sequences, kicking, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4));
        Assert.Equal(ExhibitionPhase.LivePlay, match.Snapshot.Phase);
        before = match.Snapshot.StateHash;
        Assert.False(TrySubmit(match, sequences, receiving, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.Middle));
        Assert.Equal(before, match.Snapshot.StateHash);
        Assert.Equal(ReturnVariant.Left, match.Snapshot.KickLive?.ReturnCall);
    }

    [Fact]
    public void AiReceivingTeamCannotCallAReturn()
    {
        using ExhibitionMatch match = CreateMatch(seed: 3737, fourthDown: false,
            homeControl: ControlMode.Ai, awayControl: ControlMode.Ai);
        var sequences = new long[2];
        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff &&
            snapshot.KickingTeam is not null &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        TeamSide receiving = Other(match.Snapshot.KickingTeam!.Value);
        string before = match.Snapshot.StateHash;
        Assert.False(TrySubmit(match, sequences, receiving, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.Middle));
        Assert.Equal(before, match.Snapshot.StateHash);
    }

    [Fact]
    public void PuntReturnCallsExecuteTheCommittedDirection()
    {
        var path = new Dictionary<ReturnVariant, float>();
        foreach (ReturnVariant call in new[] { ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right })
        {
            using ExhibitionMatch match = CreateMatch(seed: 3741, fourthDown: true);
            var sequences = new long[2];
            AdvanceToScrimmagePreSnap(match, sequences);
            TeamSide offense = match.Snapshot.Possession;
            TeamSide defense = Other(offense);

            Assert.True(TrySubmit(match, sequences, defense, ExhibitionCommandKind.ReturnCall,
                returnCall: call));
            match.AdvanceOneTick();
            Assert.Equal(call, match.Snapshot.ReturnCall);

            Submit(match, sequences, offense, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Punt, 0.75f, 0f, 0.94f));
            KickLiveSnapshot live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
            Assert.Equal(KickKind.Punt, live.Kind);
            Assert.Equal(call, live.ReturnCall);

            float pathY = float.NaN;
            int returnTicks = 0;
            for (int tick = 0; tick < MaximumTicks; tick++)
            {
                if (match.Snapshot.KickLive is not { } current)
                {
                    break;
                }

                if (current.Phase == KickLivePhase.Return && current.Ball.Carrier is { } carrier)
                {
                    PlayerSnapshot runner = current.Players.Players.Single(player => player.EntityId == carrier);
                    returnTicks++;
                    if (returnTicks == 60)
                    {
                        pathY = runner.PositionMeters.Y;
                    }
                }

                match.AdvanceOneTick();
            }

            KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(match.Snapshot.LastKick);
            Assert.Equal(KickKind.Punt, kick.Kind);
            Assert.Equal(KickResultKind.Returned, kick.ResultKind);
            path[call] = pathY;
            output.WriteLine(FormattableString.Invariant(
                $"{call} pathY={pathY:F2} result={kick.ResultKind} spot={kick.FinalSpotXMeters:F2}"));
        }

        Assert.True(path[ReturnVariant.Left] + 0.75f < path[ReturnVariant.Middle],
            $"A left punt return must run left of middle: {path[ReturnVariant.Left]:F2} vs {path[ReturnVariant.Middle]:F2}.");
        Assert.True(path[ReturnVariant.Middle] + 0.75f < path[ReturnVariant.Right],
            $"A right punt return must run right of middle: {path[ReturnVariant.Middle]:F2} vs {path[ReturnVariant.Right]:F2}.");
    }

    [Fact]
    public void PuntFairCatchEndsAtTheCatchWithTheReceivingSpot()
    {
        using ExhibitionMatch match = CreateMatch(seed: 3751, fourthDown: true);
        var sequences = new long[2];
        AdvanceToScrimmagePreSnap(match, sequences);
        TeamSide offense = match.Snapshot.Possession;
        TeamSide defense = Other(offense);

        Assert.True(TrySubmit(match, sequences, defense, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.FairCatch));
        match.AdvanceOneTick();
        Assert.Equal(ReturnVariant.FairCatch, match.Snapshot.ReturnCall);

        Submit(match, sequences, offense, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Punt, 0.75f, 0f, 0.94f));
        KickLiveSnapshot live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.Equal(ReturnVariant.FairCatch, live.ReturnCall);

        float lastBallX = float.NaN;
        for (int tick = 0; tick < MaximumTicks; tick++)
        {
            if (match.Snapshot.KickLive is not { } current)
            {
                break;
            }

            lastBallX = current.Ball.PositionMeters.X;
            match.AdvanceOneTick();
        }

        KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(match.Snapshot.LastKick);
        Assert.Equal(KickResultKind.FairCatch, kick.ResultKind);
        Assert.Equal(0f, kick.ReturnYards);
        Assert.Equal(defense, match.Snapshot.Possession);
        Assert.Equal(kick.FinalSpotXMeters, match.Snapshot.LastRuling?.SpotMeters.X);
        Assert.True(float.IsFinite(lastBallX) && MathF.Abs(lastBallX - kick.FinalSpotXMeters) < 0.75f,
            $"The fair catch must be spotted at the catch: ball={lastBallX:F2} spot={kick.FinalSpotXMeters:F2}.");
        output.WriteLine(FormattableString.Invariant(
            $"fairCatch catchX={lastBallX:F2} spot={kick.FinalSpotXMeters:F2} possession={match.Snapshot.Possession}"));
    }

    [Fact]
    public void ScrimmageReturnCallIsRejectedOutsideTheFourthDownPuntWindow()
    {
        using ExhibitionMatch match = CreateMatch(seed: 3761, fourthDown: false);
        var sequences = new long[2];
        AdvanceToScrimmageSelection(match, sequences);
        ExhibitionSnapshot snapshot = match.Snapshot;
        Assert.Equal(ExhibitionPhase.PlaySelection, snapshot.Phase);
        Assert.NotEqual(4, snapshot.DownDistance.Down);
        TeamSide defense = Other(snapshot.Possession);
        string before = snapshot.StateHash;
        Assert.False(TrySubmit(match, sequences, defense, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.FairCatch));
        Assert.Equal(before, match.Snapshot.StateHash);
    }

    [Fact]
    public void FourthDownSelectionReturnCallSurvivesTheScrimmageRebuild()
    {
        using ExhibitionMatch match = CreateMatch(seed: 3767, fourthDown: true);
        var sequences = new long[2];
        AdvanceToScrimmageSelection(match, sequences);
        ExhibitionSnapshot snapshot = match.Snapshot;
        Assert.Equal(ExhibitionPhase.PlaySelection, snapshot.Phase);
        Assert.Equal(4, snapshot.DownDistance.Down);
        TeamSide offense = snapshot.Possession;
        TeamSide defense = Other(offense);

        Assert.True(TrySubmit(match, sequences, defense, ExhibitionCommandKind.ReturnCall,
            returnCall: ReturnVariant.FairCatch));
        match.AdvanceOneTick();
        Assert.Equal(ReturnVariant.FairCatch, match.Snapshot.ReturnCall);

        Submit(match, sequences, offense, ExhibitionCommandKind.SelectOffensePlay,
            playId: RulesFixture.Offense.Id);
        Submit(match, sequences, defense, ExhibitionCommandKind.SelectDefensePlay,
            playId: RulesFixture.Defense.Id);
        Assert.Equal(ExhibitionPhase.PreSnap, match.Snapshot.Phase);
        Assert.Equal(ReturnVariant.FairCatch, match.Snapshot.ReturnCall);

        Submit(match, sequences, offense, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Punt, 0.75f, 0f, 0.94f));
        KickLiveSnapshot live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.Equal(ReturnVariant.FairCatch, live.ReturnCall);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AiKickerHoldsKickoffForAHumanReturnCall(bool callReturn)
    {
        int? measured = null;
        foreach ((ControlMode home, ControlMode away) in new[]
                 {
                     (ControlMode.Human, ControlMode.Ai), (ControlMode.Ai, ControlMode.Human)
                 })
        {
            using ExhibitionMatch match = CreateMatch(seed: 3791, fourthDown: false, homeControl: home, awayControl: away);
            var sequences = new long[2];
            RunUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss ||
                (snapshot.DownDistance.IsKickoff && snapshot.KickingTeam is not null &&
                 snapshot.Phase == ExhibitionPhase.PreSnap));
            if (match.Snapshot.Phase == ExhibitionPhase.CoinToss && away == ControlMode.Human)
            {
                Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                    tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);
            }

            RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff && snapshot.KickingTeam is not null &&
                snapshot.Phase == ExhibitionPhase.PreSnap);
            TeamSide kicking = match.Snapshot.KickingTeam!.Value;
            if ((kicking == TeamSide.Home ? home : away) != ControlMode.Ai)
            {
                continue;
            }

            if (callReturn)
            {
                Assert.True(TrySubmit(match, sequences, Other(kicking), ExhibitionCommandKind.ReturnCall,
                    returnCall: ReturnVariant.Left));
            }

            int ticks = 0;
            while (match.Snapshot.KickLive is null && ticks < MaximumTicks)
            {
                match.AdvanceOneTick();
                ticks++;
            }

            Assert.NotNull(match.Snapshot.KickLive);
            measured = ticks;
            output.WriteLine(FormattableString.Invariant($"callReturn={callReturn} kickAfterTicks={ticks}"));
            break;
        }

        Assert.True(measured.HasValue, "No configuration produced an AI kickoff to a human receiver.");
        if (callReturn)
        {
            Assert.InRange(measured!.Value, 2 * ExhibitionMatch.TickRateHz - 2, 2 * ExhibitionMatch.TickRateHz + 2);
        }
        else
        {
            Assert.InRange(measured!.Value, 5 * ExhibitionMatch.TickRateHz - 2, 5 * ExhibitionMatch.TickRateHz + 2);
        }
    }

    [Theory]
    [InlineData(KickKind.Punt)]
    [InlineData(KickKind.FieldGoal)]
    public void AiFourthDownKickAgainstHumanDefenseLinesUpAsKickUnitFromTheCall(KickKind kind)
    {
        // The human away side elects to kick, so the AI home side owns the first (fourth) down.
        using ExhibitionMatch match = CreateMatch(seed: 3790, fourthDown: true,
            homeControl: ControlMode.Ai, awayControl: ControlMode.Human, coach: new FourthDownKickCoach(kind));
        var sequences = new long[2];
        match.AdvanceOneTick();
        Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Kick);
        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff && snapshot.KickingTeam is not null &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        TeamSide human = TeamSide.Away;
        TeamSide ai = TeamSide.Home;
        if (match.Snapshot.KickingTeam == human)
        {
            Submit(match, sequences, human, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4));
        }

        RunUntil(match, static snapshot => !snapshot.DownDistance.IsKickoff &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        Assert.Equal(ai, match.Snapshot.Possession);
        Assert.Equal(4, match.Snapshot.DownDistance.Down);

        // The kick is committed from the call: no scrimmage formation is ever aligned for this down.
        RunUntil(match, static snapshot => snapshot.Phase != ExhibitionPhase.PlaySelection);
        Assert.Equal(ExhibitionPhase.PreSnap, match.Snapshot.Phase);
        Assert.Null(match.Snapshot.ActivePlaySnapshot);
        Assert.Equal(kind, match.PlannedAiKickKind);

        if (kind == KickKind.Punt)
        {
            Assert.True(TrySubmit(match, sequences, human, ExhibitionCommandKind.ReturnCall,
                returnCall: ReturnVariant.FairCatch));
        }
        else
        {
            Submit(match, sequences, human, ExhibitionCommandKind.SelectDefensePlay,
                playId: RulesFixture.Defense.Id);
            Assert.Equal(RulesFixture.Defense.Id, match.Snapshot.SelectedDefensePlayId);
        }

        for (int tick = 0; tick < MaximumTicks && match.Snapshot.KickLive is null; tick++)
        {
            Assert.Null(match.Snapshot.ActivePlaySnapshot);
            match.AdvanceOneTick();
        }

        KickLiveSnapshot live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.Equal(kind, live.Kind);
        if (kind == KickKind.Punt)
        {
            Assert.Equal(ReturnVariant.FairCatch, live.ReturnCall);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AiLastPlayFieldGoalOnEarlyDownLinesUpAsKickUnitWithoutScrimmageAlignment(int down)
    {
        using ExhibitionMatch match = CreateMatch(seed: 3795ul + (ulong)down, fourthDown: false,
            homeControl: ControlMode.Ai, awayControl: ControlMode.Ai,
            coach: new EarlyDownFieldGoalCoach(down), startingDown: down);
        RunUntil(match, static snapshot => !snapshot.DownDistance.IsKickoff &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        Assert.Equal(down, match.Snapshot.DownDistance.Down);

        // Last-play field goals on downs 1-3 are planned at PlaySelection, never after a scrimmage formation.
        RunUntil(match, static snapshot => snapshot.Phase != ExhibitionPhase.PlaySelection);
        Assert.Equal(ExhibitionPhase.PreSnap, match.Snapshot.Phase);
        Assert.Null(match.Snapshot.ActivePlaySnapshot);
        Assert.Equal(KickKind.FieldGoal, match.PlannedAiKickKind);

        for (int tick = 0; tick < MaximumTicks && match.Snapshot.KickLive is null; tick++)
        {
            Assert.Null(match.Snapshot.ActivePlaySnapshot);
            match.AdvanceOneTick();
        }

        KickLiveSnapshot live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.Equal(KickKind.FieldGoal, live.Kind);
    }

    [Fact]
    public void AiVsAiFourthDownScrimmageAlignmentNeverFlipsToKickAtSnap()
    {
        var coach = new FlippingFourthDownCoach();
        using ExhibitionMatch match = CreateMatch(seed: 3799, fourthDown: true,
            homeControl: ControlMode.Ai, awayControl: ControlMode.Ai, coach: coach);
        RunUntil(match, static snapshot => !snapshot.DownDistance.IsKickoff &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        Assert.Equal(4, match.Snapshot.DownDistance.Down);

        // Selection chooses to go for it and aligns a scrimmage play.
        RunUntil(match, static snapshot => snapshot.Phase != ExhibitionPhase.PlaySelection);
        Assert.Equal(ExhibitionPhase.PreSnap, match.Snapshot.Phase);
        Assert.NotNull(match.Snapshot.ActivePlaySnapshot);
        Assert.Null(match.PlannedAiKickKind);
        Assert.Equal(1, coach.FourthDownCalls);

        // Even though the coach would now return a field goal if re-queried in PreSnap, the aligned scrimmage
        // play must snap without flipping to a kick.
        RunUntil(match, static snapshot => snapshot.Phase != ExhibitionPhase.PreSnap);
        Assert.Equal(ExhibitionPhase.LivePlay, match.Snapshot.Phase);
        Assert.Null(match.Snapshot.KickLive);
        Assert.NotNull(match.Snapshot.ActivePlaySnapshot);
        Assert.Equal(1, coach.FourthDownCalls);
    }

    /// <summary>Always elects the given fourth-down kick for the team in possession.</summary>
    private sealed class FourthDownKickCoach(KickKind kind) : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed) => choices[0];

        public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) =>
            snapshot.Possession == team && snapshot.DownDistance is { Down: 4, IsKickoff: false, IsTryAttempt: false }
                ? new KickIntent(kind, kind == KickKind.Punt ? 0.75f : 0.88f, 0f, kind == KickKind.Punt ? 0.94f : 0.68f)
                : null;
    }

    /// <summary>Elects a field goal on the configured early down (simulating a last-play-of-half FG).</summary>
    private sealed class EarlyDownFieldGoalCoach(int down) : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed) => choices[0];

        public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) =>
            snapshot.Possession == team && snapshot.DownDistance is { IsKickoff: false, IsTryAttempt: false } d && d.Down == down
                ? new KickIntent(KickKind.FieldGoal, 0.88f, 0f, 0.68f)
                : null;
    }

    /// <summary>Goes for it on the first 4th-down query, then would flip to a field goal if queried again.</summary>
    private sealed class FlippingFourthDownCoach : ISituationalAiCoach
    {
        public int FourthDownCalls { get; private set; }

        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed) => choices[0];

        public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed)
        {
            if (snapshot.Possession == team && snapshot.DownDistance is { Down: 4, IsKickoff: false, IsTryAttempt: false })
            {
                FourthDownCalls++;
                return FourthDownCalls > 1
                    ? new KickIntent(KickKind.FieldGoal, 0.88f, 0f, 0.68f)
                    : null;
            }

            return null;
        }
    }

    private static void AdvanceToOpeningKickoff(ExhibitionMatch match, long[] sequences)
    {
        match.AdvanceOneTick();
        Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);
        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff &&
            snapshot.KickingTeam is not null &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
    }

    private static void AdvanceToScrimmageSelection(ExhibitionMatch match, long[] sequences)
    {
        AdvanceToOpeningKickoff(match, sequences);
        TeamSide kicking = match.Snapshot.KickingTeam!.Value;
        Submit(match, sequences, kicking, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4));
        RunUntil(match, static snapshot => !snapshot.DownDistance.IsKickoff &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
    }

    private static void AdvanceToScrimmagePreSnap(ExhibitionMatch match, long[] sequences)
    {
        AdvanceToScrimmageSelection(match, sequences);
        if (match.Snapshot.Phase != ExhibitionPhase.PlaySelection)
        {
            return;
        }

        TeamSide offense = match.Snapshot.Possession;
        TeamSide defense = Other(offense);
        Submit(match, sequences, offense, ExhibitionCommandKind.SelectOffensePlay,
            playId: RulesFixture.Offense.Id);
        Submit(match, sequences, defense, ExhibitionCommandKind.SelectDefensePlay,
            playId: RulesFixture.Defense.Id);
        Assert.Equal(ExhibitionPhase.PreSnap, match.Snapshot.Phase);
    }

    private static bool TrySubmit(ExhibitionMatch match, long[] sequences, TeamSide team,
        ExhibitionCommandKind kind, ReturnVariant? returnCall = null, long? sequence = null)
    {
        long next = sequence ?? sequences[(int)team] + 1;
        ExhibitionSnapshot snapshot = match.Snapshot;
        var command = new ExhibitionCommand(1, snapshot.MatchId, next,
            new SimulationTick(snapshot.GameTick.Value + 1), team, kind)
        {
            ReturnCall = returnCall
        };
        if (!match.Submit(team, command))
        {
            return false;
        }

        sequences[(int)team] = next;
        return true;
    }

    private static void Submit(ExhibitionMatch match, long[] sequences, TeamSide team,
        ExhibitionCommandKind kind, CoinTossCall? tossCall = null, CoinTossChoice? tossChoice = null,
        KickIntent? kick = null, string? playId = null, ReturnVariant? returnCall = null)
    {
        long sequence = sequences[(int)team] + 1;
        ExhibitionSnapshot snapshot = match.Snapshot;
        var command = new ExhibitionCommand(1, snapshot.MatchId, sequence,
            new SimulationTick(snapshot.GameTick.Value + 1), team, kind,
            PlayId: playId, TossCall: tossCall, TossChoice: tossChoice, Kick: kick)
        {
            ReturnCall = returnCall
        };
        Assert.True(match.Submit(team, command), $"Rejected {kind} for {team}.");
        sequences[(int)team] = sequence;
        match.AdvanceOneTick();
    }

    private static void RunUntil(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> done)
    {
        for (int tick = 0; tick < MaximumTicks && !done(match.Snapshot); tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(done(match.Snapshot), $"Condition not reached; phase={match.Snapshot.Phase}.");
    }

    private static TeamSide Other(TeamSide team) => team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

    private static ExhibitionMatch CreateMatch(ulong seed, bool fourthDown,
        ControlMode homeControl = ControlMode.Human, ControlMode awayControl = ControlMode.Human,
        ISituationalAiCoach? coach = null, int? startingDown = null)
    {
        string baseDirectory = ExhibitionFactory.FindDefaultContentBaseDirectory();
        string plays = Path.Combine(baseDirectory, "plays");
        TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(baseDirectory, "teams"));
        TeamDefinition home = catalog.Get("ironworks-forge");
        TeamDefinition away = catalog.Get("sunbelt-zephyrs");
        ImmutableArray<PlayDefinition> special = SpecialTeamsPlaybooks.Load(plays);
        PlayDefinition block = special.Single(static play => play.Id == "field-goal-block");
        PlayDefinition safe = special.Single(static play => play.Id == "field-goal-safe");
        var resolver = new SpecialTeamsResolver(Rules,
            team => DepthChartResolver.SelectKickerPlayer(team == TeamSide.Home ? home : away).Kicker!,
            team => DepthChartResolver.SelectPunterPlayer(team == TeamSide.Home ? home : away).Kicker!,
            block,
            safe);
        var config = new ExhibitionConfig(
            HomeTeamId: home.Id,
            AwayTeamId: away.Id,
            HomeControl: homeControl,
            AwayControl: awayControl,
            Ruleset: Rules,
            Seed: seed,
            QuarterLengthSeconds: 600,
            OvertimeEnabled: false);
        IGameProgression progression = startingDown is { } down
            ? new StartingDownProgression(down)
            : fourthDown
                ? new StartingDownProgression(4)
                : new ExhibitionGameProgression(Rules, ExhibitionMatch.TickRateHz);
        return new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense],
            progression: progression,
            specialTeams: resolver,
            coach: coach,
            homeTeam: home,
            awayTeam: away);
    }

    /// <summary>Starts every scrimmage series on a chosen down so targeted kick tests do not need filler plays.</summary>
    private sealed class StartingDownProgression(int down) : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(Rules, ExhibitionMatch.TickRateHz);

        public GameClockState TickClock(GameClockState clock) => _baseline.TickClock(clock);

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(yardsFromOwnGoal, attackSign) with { Down = down };

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }
}

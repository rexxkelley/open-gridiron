// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

/// <summary>
/// #37 receiving-team return calls: the committed variant must deterministically bias the live return
/// lane and blocking emphasis without scripting the outcome. A punt fair catch must end at the catch spot.
/// </summary>
public sealed class ReturnCallTests(ITestOutputHelper output)
{
    private static readonly TeamCatalog Teams = TeamCatalog.LoadDefaultTeams();
    private static readonly TeamDefinition Home = Teams.Get("ironworks-forge");
    private static readonly TeamDefinition Away = Teams.Get("harbor-sentinels");
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;

    [Fact]
    public void KickoffReturnCallsBiasTheLaneAndMirrorWithTheField()
    {
        var north = new Dictionary<ReturnVariant, float>();
        var south = new Dictionary<ReturnVariant, float>();
        foreach (ReturnVariant call in new[] { ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right })
        {
            north[call] = RunReturn(KickoffStart(seed: 42, aim: 0, power: 0.82f, attackSign: 1, call: call));
            south[call] = RunReturn(KickoffStart(seed: 42, aim: 0, power: 0.82f, attackSign: -1, call: call));
            output.WriteLine(FormattableString.Invariant(
                $"{call} +1={north[call]:F2} -1={south[call]:F2}"));
        }

        Assert.True(north[ReturnVariant.Left] + 1.5f < north[ReturnVariant.Middle],
            $"A left kickoff return must finish left of middle: {north[ReturnVariant.Left]:F2} vs {north[ReturnVariant.Middle]:F2}.");
        Assert.True(north[ReturnVariant.Middle] + 1.5f < north[ReturnVariant.Right],
            $"A right kickoff return must finish right of middle: {north[ReturnVariant.Middle]:F2} vs {north[ReturnVariant.Right]:F2}.");
        Assert.True(south[ReturnVariant.Left] - 1.5f > south[ReturnVariant.Middle],
            $"A left kickoff return must mirror on the opposite field: {south[ReturnVariant.Left]:F2} vs {south[ReturnVariant.Middle]:F2}.");
        Assert.True(south[ReturnVariant.Middle] - 1.5f > south[ReturnVariant.Right],
            $"A right kickoff return must mirror on the opposite field: {south[ReturnVariant.Middle]:F2} vs {south[ReturnVariant.Right]:F2}.");
    }

    [Fact]
    public void PuntReturnCallsBiasTheLaneAndKeepTheSameFieldedSpot()
    {
        var lanes = new Dictionary<ReturnVariant, (float Fielded, float Final)>();
        foreach (ReturnVariant call in new[] { ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right })
        {
            using var play = new LiveKickPlay(PuntStart(seed: 42, power: 0.75f, aim: 0, call: call));
            int returnTick = AdvanceUntil(play, KickLivePhase.Return, 600);
            Assert.True(returnTick >= 0, $"The {call} punt never reached the return phase.");
            LiveActorState fielded = Carrier(play);
            var trail = new List<float>();
            for (int tick = 0; tick < 60; tick++)
            {
                play.Advance();
                if (tick % 10 == 9)
                {
                    trail.Add(Carrier(play).Y);
                }
            }

            AdvanceUntilComplete(play, 900);
            LiveActorState final = Carrier(play);
            lanes[call] = (fielded.Y, final.Y);
            output.WriteLine(FormattableString.Invariant(
                $"{call} fieldedY={fielded.Y:F2} trail=[{string.Join(',', trail.Select(y => y.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))}] finishY={final.Y:F2} outcome={play.Outcome}"));
            Assert.Equal(KickResultKind.Returned, play.Outcome!.ResultKind);
        }

        Assert.True(MathF.Abs(lanes[ReturnVariant.Left].Fielded - lanes[ReturnVariant.Middle].Fielded) < 0.01f &&
            MathF.Abs(lanes[ReturnVariant.Middle].Fielded - lanes[ReturnVariant.Right].Fielded) < 0.01f,
            "The call must not change where the punt is fielded.");
        Assert.True(lanes[ReturnVariant.Left].Final + 1.5f < lanes[ReturnVariant.Middle].Final,
            $"A left punt return must finish left of middle: {lanes[ReturnVariant.Left].Final:F2} vs {lanes[ReturnVariant.Middle].Final:F2}.");
        Assert.True(lanes[ReturnVariant.Middle].Final + 1.5f < lanes[ReturnVariant.Right].Final,
            $"A right punt return must finish right of middle: {lanes[ReturnVariant.Middle].Final:F2} vs {lanes[ReturnVariant.Right].Final:F2}.");
    }

    [Fact]
    public void PuntFairCatchCallEndsAtTheCatchSpot()
    {
        using var play = new LiveKickPlay(PuntStart(seed: 42, power: 0.75f, aim: 0, call: ReturnVariant.FairCatch));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        Assert.Equal(KickResultKind.FairCatch, outcome.ResultKind);
        Assert.Equal(KickKind.Punt, outcome.Kind);
        Assert.Equal(play.Snapshot.Ball.PositionMeters.X, outcome.FinalSpotXMeters, 3);
        Assert.Equal(0f, outcome.ReturnYards);
        Assert.Null(play.Snapshot.Ball.Carrier);
        output.WriteLine(FormattableString.Invariant(
            $"fairCatch spot={outcome.FinalSpotXMeters:F3} ticks={play.Snapshot.ElapsedTicks}"));
    }

    [Fact]
    public void ReturnCallReplaysIdenticallyAcrossTwinRunsAndDirections()
    {
        foreach (int attackSign in new[] { 1, -1 })
        {
            KickLiveStart start = KickoffStart(seed: 42, aim: 0, power: 0.82f, attackSign: attackSign,
                call: ReturnVariant.Left);
            using var first = new LiveKickPlay(start);
            using var second = new LiveKickPlay(start);
            for (int tick = 0; tick < 600; tick++)
            {
                first.Advance();
                second.Advance();
                Assert.Equal(Hash(first.Snapshot), Hash(second.Snapshot));
            }

            Assert.Equal(first.Outcome, second.Outcome);
            output.WriteLine(FormattableString.Invariant(
                $"direction={attackSign} outcome={first.Outcome} ticks={first.Snapshot.ElapsedTicks}"));
        }
    }

    [Fact]
    public void InvalidReturnCallStartsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new LiveKickPlay(
            KickoffStart(seed: 42, aim: 0, call: ReturnVariant.FairCatch)));
        Assert.Throws<ArgumentException>(() => new LiveKickPlay(OnsideStart(seed: 42, call: ReturnVariant.Left)));
        Assert.Throws<ArgumentException>(() => new LiveKickPlay(
            PuntStart(seed: 42, power: 0.75f, aim: 0) with
            {
                Kind = KickKind.FieldGoal,
                Intent = new KickIntent(KickKind.FieldGoal, 0.8f, 0, 0.7f),
                ReturnCall = ReturnVariant.Middle
            }));
        Assert.Throws<ArgumentException>(() => new LiveKickPlay(
            KickoffStart(seed: 42, aim: 0) with { ReturnCall = (ReturnVariant)99 }));
    }

    private static LiveActorState Carrier(LiveKickPlay play)
    {
        EntityId carrier = Assert.IsType<EntityId>(play.Snapshot.Ball.Carrier);
        PlayerSnapshot player = play.Snapshot.Players.Players.Single(candidate => candidate.EntityId == carrier);
        return new LiveActorState(player.PositionMeters.X, player.PositionMeters.Y);
    }

    private readonly record struct LiveActorState(float X, float Y);

    private static float RunReturn(KickLiveStart start)
    {
        using var play = new LiveKickPlay(start);
        int returnTick = AdvanceUntil(play, KickLivePhase.Return, 600);
        Assert.True(returnTick >= 0, $"Kick never reached the return phase: phase={play.Snapshot.Phase}");
        AdvanceUntilComplete(play, 900);
        return Carrier(play).Y;
    }

    private static KickLiveStart KickoffStart(ulong seed, float aim, float power = 0.88f,
        int attackSign = 1, ReturnVariant? call = null)
    {
        float tee = ScrimmageSpots.WorldX(Rules.KickoffSpotYards, attackSign);
        return new KickLiveStart(new MatchId(1), KickKind.Kickoff, TeamSide.Home, Home, Away, attackSign,
            tee, tee, new KickIntent(KickKind.Kickoff, power, aim, MathF.PI / 4), Rules, seed, 1000,
            ReturnCall: call);
    }

    private static KickLiveStart OnsideStart(ulong seed, ReturnVariant? call)
    {
        float tee = ScrimmageSpots.WorldX(Rules.KickoffSpotYards, 1);
        return new KickLiveStart(new MatchId(1), KickKind.OnsideKick, TeamSide.Home, Home, Away, 1,
            tee, tee, new KickIntent(KickKind.OnsideKick, 0.9f, 0, 0.15f), Rules, seed, 1000,
            ReturnCall: call);
    }

    private static KickLiveStart PuntStart(ulong seed, float power, float aim, ReturnVariant? call = null)
    {
        float line = ScrimmageSpots.WorldX(35, 1);
        float spot = line - 14 * (float)FootballUnits.MetersPerYard;
        return new KickLiveStart(new MatchId(1), KickKind.Punt, TeamSide.Home, Home, Away, 1, spot, line,
            new KickIntent(KickKind.Punt, power, aim, 0.94f), Rules, seed, 1000, ReturnCall: call);
    }

    private static int AdvanceUntil(LiveKickPlay play, KickLivePhase phase, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks; tick++)
        {
            if (play.Snapshot.Phase == phase)
            {
                return tick;
            }

            play.Advance();
        }

        return play.Snapshot.Phase == phase ? maximumTicks : -1;
    }

    private static void AdvanceUntilComplete(LiveKickPlay play, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks && !play.Complete; tick++)
        {
            play.Advance();
        }
    }

    private static ulong Hash(KickLiveSnapshot snapshot)
    {
        ulong hash = 1469598103934665603;
        ulong Vector(ulong state, Vector3 value) => Mix(Mix(Mix(state, BitConverter.SingleToInt32Bits(value.X)),
            BitConverter.SingleToInt32Bits(value.Y)), BitConverter.SingleToInt32Bits(value.Z));
        foreach (PlayerSnapshot player in snapshot.Players.Players)
        {
            hash = Mix(hash, player.EntityId.Value);
            hash = Vector(hash, player.PositionMeters);
            hash = Vector(hash, player.VelocityMetersPerSecond);
        }

        hash = Vector(hash, snapshot.Ball.PositionMeters);
        hash = Vector(hash, snapshot.Ball.VelocityMetersPerSecond);
        hash = Mix(hash, (int)snapshot.Phase);
        hash = Mix(hash, snapshot.ElapsedTicks);
        hash = Mix(hash, snapshot.Ball.Carrier?.Value ?? 0);
        hash = Mix(hash, (int?)snapshot.ReturnCall ?? -1);
        if (snapshot.Outcome is { } final)
        {
            hash = Mix(hash, (int)final.ResultKind);
            hash = Mix(hash, BitConverter.SingleToInt32Bits(final.FinalSpotXMeters));
            hash = Mix(hash, BitConverter.SingleToInt32Bits(final.ReturnYards));
        }

        return hash;
    }

    private static ulong Mix(ulong hash, int value)
    {
        hash ^= (uint)value;
        return hash * 1099511628211;
    }
}

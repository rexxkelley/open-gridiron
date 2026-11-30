// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>
/// A user who takes control of the back at the handoff with a neutral stick should see him keep carrying the
/// designed path for a short window instead of planting in the backfield; a deliberate stick input takes over.
/// Every scenario drives the production authority with the typed commands the client submits each tick.
/// </summary>
public sealed class HandoffCarryAssistTests(ITestOutputHelper output)
{
    private static readonly ControllerId Controller = PlayDrill.Controller;
    private static readonly PlayerId QuarterbackId = new(1);
    private static readonly PlayerId RunningBackId = new(2);

    public static TheoryData<string, int> OffTackleRuns => new()
    {
        { "pistol-sweep", 1 },
        { "pistol-sweep", -1 },
        { "shotgun-outside-zone", 1 },
        { "weak-i-counter", 1 },
        { "weak-i-counter", -1 }
    };

    [Theory]
    [MemberData(nameof(OffTackleRuns))]
    public void NeutralStickAfterHandoff_KeepsTheBackOnTheDesignedLane(string offenseId, int attackSign)
    {
        Session session = Handoff(offenseId, attackSign);
        PlayerSnapshot start = session.Back;
        Vector2 lane = Lane(session.Options, start);
        float startSpeed = Speed(start);

        float minimum = float.PositiveInfinity;
        PlayerSnapshot back = start;
        for (int tick = 1; tick <= 30 && session.Live; tick++)
        {
            back = session.Step(default);
            minimum = MathF.Min(minimum, Speed(back));
        }

        Vector2 travel = Planar(back.PositionMeters) - Planar(start.PositionMeters);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{offenseId} sign {attackSign}: handoff speed {startSpeed:F2} m/s, min over 0.5 s {minimum:F2} m/s, " +
            $"travel {travel.Length():F2} m, toward lane {Vector2.Dot(Vector2.Normalize(travel), lane):F2}."));

        // Before the assist a neutral stick braked the back to a standstill within half a second. Turning onto the
        // designed lane may cost some speed, but the back keeps running.
        Assert.True(minimum >= 1.8f, $"The back slowed to {minimum} m/s from {startSpeed} m/s with a neutral stick.");
        Assert.True(Speed(back) >= 3f, $"The back finished the half second at only {Speed(back)} m/s.");
        Assert.True(travel.Length() >= 1.5f, $"The back only carried {travel.Length()} m in 0.5 s.");
        Assert.True(Vector2.Dot(Vector2.Normalize(travel), lane) >= 0.8f,
            $"The back drifted off the designed lane: travel {travel}, lane {lane}.");
    }

    [Theory]
    [MemberData(nameof(OffTackleRuns))]
    public void NeutralStickPastTheWindow_ReturnsControlAndTheBackSlows(string offenseId, int attackSign)
    {
        Session session = Handoff(offenseId, attackSign);
        float peak = 0;
        for (int tick = 1; tick <= 45 && session.Live; tick++)
        {
            peak = MathF.Max(peak, Speed(session.Step(default)));
        }

        PlayerSnapshot back = session.Back;
        for (int tick = 1; tick <= 45 && session.Live; tick++)
        {
            back = session.Step(default);
        }

        Assert.True(!session.Live || Speed(back) < peak * 0.5f,
            $"After the window a neutral stick should brake: {Speed(back)} m/s versus peak {peak} m/s.");
    }

    [Theory]
    [MemberData(nameof(OffTackleRuns))]
    public void DeliberateStickInput_OverridesTheAssistForTheRestOfThePlay(string offenseId, int attackSign)
    {
        Session session = Handoff(offenseId, attackSign);
        Vector2 lane = Lane(session.Options, session.Back);
        // Cut back against the designed side: the field-frame direction opposite the lane's lateral component.
        var cutback = new Vector2(0, -MathF.Sign(lane.Y));
        PlayerSnapshot back = session.Back;
        for (int tick = 1; tick <= 24 && session.Live; tick++)
        {
            back = session.Step(new MoveIntent(cutback.X, cutback.Y, Sprint: false));
        }

        Vector2 velocity = Planar(back.VelocityMetersPerSecond);
        Assert.True(Vector2.Dot(velocity, cutback) > 1.5f,
            $"The user's cutback did not take over: velocity {velocity}, cutback {cutback}.");

        // Releasing the stick after taking over does not re-engage the assist: the back brakes.
        float released = Speed(back);
        for (int tick = 1; tick <= 20 && session.Live; tick++)
        {
            back = session.Step(default);
        }

        Assert.True(Speed(back) < released, $"Neutral after an override re-engaged the assist: {Speed(back)} m/s.");
    }

    [Fact]
    public void PartialStick_BlendsTowardTheUserWithoutSnapping()
    {
        Session neutral = Handoff("pistol-sweep", 1);
        Session partial = Handoff("pistol-sweep", 1);
        Vector2 lane = Lane(neutral.Options, neutral.Back);
        var nudge = new Vector2(0, -MathF.Sign(lane.Y) * 0.25f);
        PlayerSnapshot a = neutral.Back;
        PlayerSnapshot b = partial.Back;
        for (int tick = 1; tick <= 15; tick++)
        {
            a = neutral.Step(default);
            b = partial.Step(new MoveIntent(nudge.X, nudge.Y, Sprint: false));
        }

        float neutralLateral = Vector2.Dot(Planar(a.VelocityMetersPerSecond), Vector2.Normalize(nudge));
        float partialLateral = Vector2.Dot(Planar(b.VelocityMetersPerSecond), Vector2.Normalize(nudge));
        Assert.True(partialLateral > neutralLateral + 0.3f,
            $"A partial stick should bend the back toward it: {partialLateral} vs {neutralLateral}.");
        // A raw quarter-stick would cap the back near 1.6 m/s; the blend keeps the designed pace while steering.
        Assert.True(Speed(b) > 2f, $"A partial stick should not stall the back: {Speed(b)} m/s.");
    }

    [Fact]
    public void PartialStickDuringFade_PreservesFacingAndKeepsSteering()
    {
        Session session = Handoff("pistol-sweep", 1);
        double heading = session.Back.HeadingRadians;
        var input = new MoveIntent(0.3f, 0f, Sprint: false, KeepFacing: true);
        PlayerSnapshot back = session.Back;
        for (int tick = 1; tick <= 46; tick++)
        {
            Assert.True(session.Live);
            back = session.Step(input);
            Assert.Equal(heading, back.HeadingRadians, 5);
        }

        Assert.True(back.VelocityMetersPerSecond.X > 1f, "The hold should keep the back moving through the handover.");
    }

    [Fact]
    public void AssistedCarry_ReplaysToTheSameHash()
    {
        string First() => Run(Handoff("shotgun-outside-zone", -1));
        Assert.Equal(First(), First());

        static string Run(Session session)
        {
            for (int tick = 1; tick <= 60 && session.Live; tick++)
            {
                session.Step(tick % 20 == 0 ? new MoveIntent(0.2f, 0.1f, Sprint: true) : default);
            }

            return session.Runner.ComputeStateHash();
        }
    }

    /// <summary>The designed lane direction from the back's position, in field axes.</summary>
    private static Vector2 Lane(PlayOptions options, PlayerSnapshot back)
    {
        Vector2 landmark = OffensePolicy.GetRunLane(options.Offense);
        int sign = options.AttackSign;
        float x = options.UsesFullField ? options.LineOfScrimmageXMeters + sign * landmark.X : landmark.X;
        var world = new Vector2(x, sign * landmark.Y);
        Vector2 delta = world - Planar(back.PositionMeters);
        // Mirror the designed path rule: aim at the landmark with at least some upfield lean.
        var play = new Vector2(sign * delta.X, sign * delta.Y);
        play = new Vector2(MathF.Max(0.25f * play.Length(), play.X), play.Y);
        return Vector2.Normalize(new Vector2(sign * play.X, sign * play.Y));
    }

    private static Session Handoff(string offenseId, int attackSign)
    {
        PlayOptions options = PlayScenario.Options(offenseId, CoverageShell.Cover3, 42) with
        {
            FullField = true,
            AttackSign = attackSign,
            ScriptedQuarterback = false
        };
        var session = new Session(options, PlayDrill.Create(options));
        for (int tick = 0; tick < PlayDrill.ExchangeEndTick(options.Offense); tick++)
        {
            StepResult step = session.Submit(QuarterbackId, default, BallIntent.Handoff(RunningBackId));
            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.HandoffCompleted))
            {
                return session;
            }
        }

        throw new InvalidOperationException($"{offenseId} never completed the handoff.");
    }

    private static float Speed(PlayerSnapshot player) => Planar(player.VelocityMetersPerSecond).Length();

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    private sealed class Session(PlayOptions options, MatchRunner runner)
    {
        private long _sequence;

        public PlayOptions Options { get; } = options;
        public MatchRunner Runner { get; } = runner;
        public PlayerSnapshot Back => Runner.Snapshot.Players[RunningBackId.Value - 1];

        public bool Live => Runner.Snapshot.Contact?.Diagnostics?.RepState != ContactRepState.Ended &&
            Runner.Snapshot.Passing?.Ball.Owner == RunningBackId;

        public PlayerSnapshot Step(MoveIntent move)
        {
            Submit(RunningBackId, move, default);
            return Back;
        }

        public StepResult Submit(PlayerId player, MoveIntent move, BallIntent ball)
        {
            var command = new CommandEnvelope(ContractVersion.Current, Runner.Metadata.MatchId, Controller,
                ++_sequence, new SimulationTick(Runner.Snapshot.Tick.Value + 1), player, move, ball);
            CommandReceipt receipt = Runner.Submit(Controller, command);
            Assert.True(receipt.IsScheduled, $"Command for {player} was rejected: {receipt.Rejection}.");
            return Runner.AdvanceOneTick();
        }
    }
}

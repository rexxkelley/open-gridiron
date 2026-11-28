// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless verification for the live kickoff/punt presentation contract. It builds synthetic
/// committed <see cref="KickLiveSnapshot"/> values so the client can be checked before the
/// simulation publishes live kick state.
/// </summary>
internal static class LiveKickChecks
{
    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        TeamDefinition kickingTeam = catalog.Teams[0];
        TeamDefinition receivingTeam = catalog.Teams[1];
        var config = new ExhibitionConfig(
            HomeTeamId: kickingTeam.Id,
            AwayTeamId: receivingTeam.Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Human,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 56,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        KickLiveSnapshot first = BuildSnapshot(tick: 120, elapsedTicks: 5, ballX: 12f, ballY: 0.4f, move: 0f);
        KickLiveSnapshot second = BuildSnapshot(tick: 121, elapsedTicks: 6, ballX: 19f, ballY: 1.2f, move: 1f);
        PlayOptions options = LiveKickPresentationSupport.CreateOptions(lineOfScrimmageMeters: 0f, attackSign: 1);
        PlaySetup setup = LiveKickPresentationSupport.CreateSetup(options);
        var simulation = new SimulationConfiguration(
            SimulationConfiguration.CurrentSchemaVersion,
            ExhibitionMatch.TickRateHz,
            FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters);

        var playScene = new Node3D { Name = "LiveKickCheckPlayScene" };
        var kickScene = new Node3D { Name = "LiveKickCheckKickScene" };
        host.AddChild(playScene);
        host.AddChild(kickScene);
        var playView = new PlayView(playScene, first.Players, simulation, setup, options, Colors.Blue, Colors.Red);
        ExhibitionKickPresentation? kickView = null;
        try
        {
            playView.BindLiveKick(first.Players);
            playView.CommitLiveKick(first, first);
            Require(playView.ActorCount == 22, "PlayView must accept the 22-player live kick roster.");

            Dictionary<PlayerId, ContactActor> actors = ContactActor.FindInScene(playScene);
            Require(actors.Count == 22, "PlayView must expose all 22 committed live kick actors.");
            Vector3 firstPose = actors[new PlayerId(1)].Root.Position;
            Vector3 firstReceiver = actors[new PlayerId(12)].Root.Position;
            playView.CommitLiveKick(second, first);
            Vector3 secondPose = actors[new PlayerId(1)].Root.Position;
            Vector3 secondReceiver = actors[new PlayerId(12)].Root.Position;
            Require(firstPose.DistanceTo(secondPose) > 0.20f && firstReceiver.DistanceTo(secondReceiver) > 0.20f,
                "Two committed live kick snapshots must produce distinct actor poses.");

            ExhibitionSnapshot before = BuildExhibition(config, first);
            kickView = new ExhibitionKickPresentation(kickScene, TeamSide.Home, Colors.Blue, Colors.Red);
            kickView.SetRosterTeams(kickingTeam, receivingTeam, humanKicking: false, humanReceiving: true);
            kickView.BeginLive(before, first, KickKind.Kickoff);
            Require(kickView.Live && kickView.Showing, "The kick presentation must enter its live phase.");
            Require(kickView.BallPositionForCheck.DistanceTo(PracticeField.Point(first.Ball.PositionMeters)) < 0.01f,
                "The live kick ball must start at KickLive.Ball.");

            Vector3[] frozenActors = Enumerable.Range(0, 22)
                .Select(index => kickView.GetActorForCheck(index).Root.Position)
                .ToArray();
            kickView.PresentLive(second, first);
            Require(kickView.BallPositionForCheck.DistanceTo(PracticeField.Point(second.Ball.PositionMeters)) < 0.01f,
                "The live kick ball must follow the updated KickLive.Ball.");
            kickView.Advance(6.0);
            Require(kickView.BallPositionForCheck.DistanceTo(PracticeField.Point(second.Ball.PositionMeters)) < 0.01f,
                "The old scripted return path must not move the live ball.");
            for (int index = 0; index < frozenActors.Length; index++)
            {
                Require(frozenActors[index].DistanceTo(kickView.GetActorForCheck(index).Root.Position) < 0.001f,
                    "The kick presentation must not reposition actors from its old return path.");
            }

            GD.Print("OPENGRIDIRON_LIVE_KICK_CHECKS_OK actors=22 poses=True ball=True no_scripted_return=True");
        }
        finally
        {
            kickView?.Free();
            host.RemoveChild(kickScene);
            host.RemoveChild(playScene);
            kickScene.QueueFree();
            playScene.QueueFree();
        }
    }

    private static KickLiveSnapshot BuildSnapshot(int tick, int elapsedTicks, float ballX, float ballY, float move)
    {
        var players = new PlayerSnapshot[22];
        for (int index = 0; index < players.Length; index++)
        {
            bool kicking = index < 11;
            float x = (kicking ? 2f - index * 0.7f : 24f + (index - 11) * 1.6f) +
                move * (kicking ? -0.25f : 0.9f);
            float y = (index - 5) * 1.4f;
            players[index] = new PlayerSnapshot(
                new EntityId(index + 1),
                new PlayerId(index + 1),
                new TeamId(kicking ? 1 : 2),
                new FieldPoint(x, y, 0f),
                new FieldPoint(kicking ? 0f : 3f, 0.2f, 0f),
                headingRadians: 0);
        }

        var snapshot = new MatchSnapshot(new MatchId(1), new SimulationTick(tick), players);
        var ball = new KickBallSnapshot(
            new FieldPoint(ballX, ballY, 4f),
            new FieldPoint(9f, 0.4f, 1.5f),
            InFlight: true);
        var live = new KickLiveSnapshot(snapshot, ball, KickLivePhase.Flight, elapsedTicks,
            ControlledPlayer: new EntityId(21));
        live.Validate();
        return live;
    }

    private static ExhibitionSnapshot BuildExhibition(ExhibitionConfig config, KickLiveSnapshot live) => new(
        new MatchId(1),
        live.Players.Tick,
        ExhibitionPhase.LivePlay,
        config,
        TeamSide.Home,
        TeamSide.Home,
        new ScoreState(0, 0, ImmutableArray.Create(0, 0, 0, 0), ImmutableArray.Create(0, 0, 0, 0), 3, 3),
        new GameClockState(1, IsOvertime: false, OvertimePeriod: 0, RemainingTicks: 900,
            Running: true, TwoMinuteWarningTriggered: false, QuarterLengthTicks: 900),
        new PlayClockState(RemainingTicks: 25, Running: true, ResetSeconds: 25),
        new DownDistanceState(1, 10f, 65f, 55f, IsGoalToGo: false, AttackSign: 1,
            IsTryAttempt: false, IsKickoff: true),
        ActivePlaySnapshot: null,
        SelectedOffensePlayId: null,
        SelectedDefensePlayId: null,
        PendingPenalties: ImmutableArray<PenaltyFlag>.Empty,
        LastRuling: null,
        PlayNumber: 1,
        DriveNumber: 1,
        Winner: null,
        IsTie: false,
        StateHash: "live-kick-check")
    {
        KickLive = live
    };

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

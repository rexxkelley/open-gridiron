// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

public sealed class RouteMoveTests
{
    [Fact]
    public void EveryMoveIsCalledAndRunAndTheSamePlayRepeats()
    {
        var seen = new Dictionary<RouteMove, List<(ulong Seed, string Play)>>();
        foreach (string play in new[] { "shotgun-dagger", "shotgun-trips-stick", "shotgun-smash", "i-form-pa-shot", "redzone-spacing" })
        {
            for (ulong seed = 1; seed <= 60; seed++)
            {
                using MatchRunner runner = PlayDrill.Create(Options(play, seed, skilled: true));
                PlayerAssignmentSnapshot[] moves = [.. runner.Snapshot.Intelligence!.Players.Where(static row => row.Move != RouteMove.None)];
                Assert.True(moves.Length <= 1);
                foreach (PlayerAssignmentSnapshot row in moves)
                {
                    (seen.TryGetValue(row.Move, out var plays) ? plays : seen[row.Move] = []).Add((seed, play));
                }
            }
        }

        Assert.Equal(Enum.GetValues<RouteMove>().Length - 1, seen.Count);
        foreach ((RouteMove move, List<(ulong Seed, string Play)> plays) in seen)
        {
            Assert.Equal(Run(plays[0].Play, plays[0].Seed).Hash, Run(plays[0].Play, plays[0].Seed).Hash);
            // The ball is often gone before he gets there; in some of them he has to be seen doing it.
            Assert.True(plays.Take(25).Any(play => Shows(move, Run(play.Play, play.Seed).Path)), $"Nobody ran a {move}.");
        }
    }

    /// <summary>Outward is positive: each goes one way first and then the other, except the comeback, which comes back.</summary>
    private static bool Shows(RouteMove move, List<System.Numerics.Vector2> path)
    {
        float widest = path.Max(static at => at.Y), tightest = path.Min(static at => at.Y);
        System.Numerics.Vector2 end = path[^1];
        return move switch
        {
            RouteMove.HitchAndGo => end.X > 8f && path.Zip(path.Skip(6)).Any(static pair => pair.First.X > 4f && pair.Second.X < pair.First.X + 0.1f),
            RouteMove.SlantAndGo => tightest < -1f && end.X > 9f,
            RouteMove.OutAndUp => widest > 1f && end.X > 8f,
            RouteMove.PostCorner => tightest < -0.6f && path.SkipWhile(at => at.Y > tightest).Max(static at => at.Y) > tightest + 0.6f,
            RouteMove.CornerPost => widest > 0.6f && path.SkipWhile(at => at.Y < widest).Min(static at => at.Y) < widest - 0.6f,
            RouteMove.Comeback => end.X < path.Max(static at => at.X) - 0.5f && end.Y > 0.5f,
            _ => tightest < -0.4f && path.SkipWhile(at => at.Y > tightest).Max(static at => at.Y) > tightest + 1.5f
        };
    }

    [Fact]
    public void PlaysWithoutTheOptionRunTheRouteAsDrawn()
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            using MatchRunner runner = PlayDrill.Create(Options("shotgun-verticals", seed, skilled: false));
            Assert.All(runner.Snapshot.Intelligence!.Players, static row => Assert.Equal(RouteMove.None, row.Move));
        }
    }

    private static (List<System.Numerics.Vector2> Path, string Hash) Run(string play, ulong seed)
    {
        using MatchRunner runner = PlayDrill.Create(Options(play, seed, skilled: true));
        int slot = runner.Snapshot.Intelligence!.Players.ToList().FindIndex(static row => row.Move != RouteMove.None);
        System.Numerics.Vector3 start = runner.Snapshot.Players[slot].PositionMeters;
        float outward = MathF.Sign(start.Y);
        var path = new List<System.Numerics.Vector2>();
        for (int tick = 0; tick < 200; tick++)
        {
            MatchSnapshot now = runner.AdvanceOneTick().Snapshot;
            if (now.Passing is { Ball.Phase: BallPhase.InFlight } live && live.Diagnostics.Target?.Value == slot + 1 || now.Passing is { Ball.Phase: BallPhase.Dead or BallPhase.Grounded })
            {
                break;
            }

            System.Numerics.Vector3 at = now.Players[slot].PositionMeters - start;
            path.Add(new(at.X, at.Y * outward));
        }

        return (path, runner.ComputeStateHash());
    }

    private static PlayOptions Options(string offense, ulong seed, bool skilled) => new(
        Load(offense + ".offense.json"), Load("cover1.defense.json"), CoverageShell.Man, seed, true, null, false, -20f, 1, true)
    { SkilledMovement = skilled, Press = new PressLook { Off = true } };

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));
}

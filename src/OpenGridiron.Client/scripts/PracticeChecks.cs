// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Security.Cryptography;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

internal static class PracticeChecks
{
    public static void Run(Node3D scene, IReadOnlyDictionary<PlayerId, Node3D> players,
        Action<MatchSnapshot> applyPoses, Func<MatchRunner> createRunner)
    {
        CheckField(scene.GetNode<Node3D>("Field"));
        using var direct = createRunner();
        using var splitFrames = createRunner();
        using var catchUpFrame = createRunner();
        string initialHash = direct.ComputeStateHash();
        Require(splitFrames.ComputeStateHash() == initialHash && catchUpFrame.ComputeStateHash() == initialHash,
            "Tick-zero metadata and roster must match.");

        PrintCheckpoint(direct);
        var expected = new List<StepResult>(3);
        long sequence = 0;
        for (int tick = 1; tick <= 3; tick++)
        {
            if (IntentFor(tick) is { } intent)
            {
                var command = new CommandEnvelope(ContractVersion.Current, direct.Snapshot.MatchId, new ControllerId(1),
                    ++sequence, new SimulationTick(tick), new PlayerId(1), intent);
                Require(direct.Submit(new ControllerId(1), command).IsScheduled, "Direct command must be admitted.");
            }

            StepResult result = direct.AdvanceOneTick();
            expected.Add(result);
            PrintCheckpoint(direct);
        }

        Require(expected[0].Events.Count == 1 && expected[1].Events.Count == 0 && expected[2].Events.Count == 1,
            "Expected movement facts only at ticks 1 and 3.");

        var presented = new List<MatchSnapshot>(3);
        CheckPacing(splitFrames, expected, split: true, presented.Add);
        CheckPacing(catchUpFrame, expected, split: false);
        string finalHash = direct.ComputeStateHash();
        Require(splitFrames.ComputeStateHash() == finalHash && catchUpFrame.ComputeStateHash() == finalHash,
            "Different presentation pacing must yield the same canonical checkpoint.");

        Require(players.Count == 22, "Expected 22 player placeholders.");
        Vector3 initialPosition = players[PracticeDrill.Player].Position;
        foreach (MatchSnapshot snapshot in presented)
        {
            applyPoses(snapshot);
            foreach (PlayerSnapshot pose in snapshot.Players)
            {
                Node3D player = players[pose.PlayerId];
                var position = pose.PositionMeters;
                Require(Near(player.Position, new Vector3(position.X, position.Z, -position.Y)), "Pose position map.");
                var forward = new Vector3((float)Math.Cos(pose.HeadingRadians), 0, -(float)Math.Sin(pose.HeadingRadians));
                Require(Near(player.Basis.Z, forward), "Pose facing map.");
            }
        }

        Require(!Near(initialPosition, players[PracticeDrill.Player].Position), "Accepted input must move the capsule.");
        CheckPauseAndBudget(createRunner);
    }

    private static void PrintCheckpoint(MatchRunner runner)
    {
        byte[] checkpoint = runner.CaptureCheckpoint();
        string hash = Convert.ToHexStringLower(SHA256.HashData(checkpoint));
        // OGK1 bytes after the magic and metadata digest can also be compared with a CLI using different metadata.
        string payload = Convert.ToHexStringLower(SHA256.HashData(checkpoint.AsSpan(36)));
        GD.Print($"OPENGRIDIRON_PRACTICE_HASH tick={runner.Snapshot.Tick.Value} sha256={hash} payload_sha256={payload}");
    }

    private static void CheckPacing(MatchRunner runner, List<StepResult> expected, bool split,
        Action<MatchSnapshot>? onMatch = null)
    {
        var driver = new PracticeDriver(runner);
        var controller = new PracticeController(runner);
        int count = 0;
        void Submit()
        {
            long tick = runner.Snapshot.Tick.Value + 1;
            if (IntentFor(tick) is { } intent)
            {
                Require(controller.Submit(intent).IsScheduled, "Client command must be admitted.");
            }
            else if (split)
            {
                MatchSnapshot before = runner.Snapshot;
                Require(controller.Submit(new MoveIntent(float.NaN, 0, false)).Rejection == CommandRejection.NonfiniteIntent,
                    "Authority must reject nonfinite movement.");
                var wrongPlayer = new CommandEnvelope(ContractVersion.Current, before.MatchId, PracticeDrill.Controller,
                    2, new SimulationTick(tick), new PlayerId(2), new MoveIntent(-1, 0, false));
                Require(runner.Submit(PracticeDrill.Controller, wrongPlayer).Rejection == CommandRejection.UnauthorizedController,
                    "Authority must reject control of another player.");
                Require(ReferenceEquals(before, runner.Snapshot), "Rejected admission must preserve the committed snapshot.");
            }
        }

        void Compare(StepResult actual)
        {
            StepResult baseline = expected[count++];
            Require(actual.Snapshot.MatchId == baseline.Snapshot.MatchId &&
                actual.Snapshot.Tick == baseline.Snapshot.Tick &&
                actual.Snapshot.Players.SequenceEqual(baseline.Snapshot.Players) &&
                actual.Events.SequenceEqual(baseline.Events) &&
                actual.AppliedCommands.SequenceEqual(baseline.AppliedCommands), "Per-tick direct runner parity.");
            onMatch?.Invoke(actual.Snapshot);
        }

        double step = runner.Configuration.StepSeconds;
        if (split)
        {
            for (int i = 0; i < 6; i++)
            {
                driver.AdvanceFrame(step / 2, Submit, Compare);
                Require(count == (i + 1) / 2, "Half-step accumulation.");
            }
        }
        else
        {
            driver.AdvanceFrame(step * 3, Submit, Compare);
        }

        Require(count == expected.Count, "All planned ticks committed.");
    }

    private static MoveIntent? IntentFor(long tick) => tick switch
    {
        1 => new MoveIntent(1, 0, false),
        3 => new MoveIntent(0, 1, false),
        _ => null
    };

    private static void CheckPauseAndBudget(Func<MatchRunner> createRunner)
    {
        using var runner = createRunner();
        var driver = new PracticeDriver(runner);
        int samples = 0;
        void Sample() => samples++;
        Require(driver.StepWhilePaused(Sample) is null && samples == 0, "Step is available only while paused.");
        driver.AdvanceFrame(runner.Configuration.StepSeconds / 2, Sample);
        driver.TogglePause();
        driver.AdvanceFrame(10, Sample);
        Require(samples == 0 && runner.Snapshot.Tick.Value == 0, "Pause suspends input and pacing.");
        Require(driver.StepWhilePaused(Sample)?.Snapshot.Tick.Value == 1 && samples == 1, "Paused step commits one tick.");
        driver.TogglePause();
        driver.AdvanceFrame(runner.Configuration.StepSeconds / 2, Sample);
        Require(samples == 1, "Resume starts with a fresh accumulator.");
        driver.AdvanceFrame(10, Sample);
        Require(samples == 1 + PracticeDriver.MaximumTicksPerFrame, "A stall must obey the catch-up cap.");
        driver.AdvanceFrame(runner.Configuration.StepSeconds / 2, Sample);
        Require(samples == 1 + PracticeDriver.MaximumTicksPerFrame, "Excess backlog must be discarded.");

        // Includes driver, authority admission and commits, without renderer or GPU timing.
        var controller = new PracticeController(runner);
        Action held = () => controller.Submit(new MoveIntent(1, 0, false));
        double elapsed = runner.Configuration.StepSeconds * PracticeDriver.MaximumTicksPerFrame;
        for (int i = 0; i < 250; i++)
        {
            driver.AdvanceFrame(elapsed, held);
        }

        const int frames = 2500;
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < frames; i++)
        {
            driver.AdvanceFrame(elapsed, held);
        }

        double measured = Stopwatch.GetElapsedTime(start).TotalMicroseconds / (frames * PracticeDriver.MaximumTicksPerFrame);
        GD.Print(FormattableString.Invariant($"OPENGRIDIRON_PRACTICE_PACING mean_us_per_tick={measured:F2} ticks=10000"));
    }

    private static void CheckField(Node3D field)
    {
        var turf = field.GetNode<MeshInstance3D>("Turf");
        Require(Near(turf.Position, Vector3.Zero), "Field origin.");
        Require(((PlaneMesh)turf.Mesh).Size.IsEqualApprox(new Vector2(91.44f, 48.768f)), "Field of play dimensions.");
        Require(Near(PracticeField.Point(1, 2, 3), new Vector3(1, 3, -2)), "World coordinate transform.");
        Require(Near(PracticeField.Point(1).Cross(PracticeField.Point(0, 1)), Vector3.Up), "World transform handedness.");
        foreach (int sign in new[] { -1, 1 })
        {
            string suffix = sign < 0 ? "Negative" : "Positive";
            Require(Near(field.GetNode<Node3D>("GoalLine" + suffix).Position, new Vector3(sign * 45.72f, 0.015f, 0)),
                "Goal line placement.");
            Require(Near(field.GetNode<Node3D>("EndLine" + suffix).Position, new Vector3(sign * 54.864f, 0.015f, 0)),
                "End line placement.");
            Require(Near(field.GetNode<Node3D>("Sideline" + suffix).Position, new Vector3(0, 0.017f, -sign * 24.384f)),
                "Sideline placement.");
        }

        CheckEndZone(field.GetNode<MeshInstance3D>("HomeEndZone"), -1);
        CheckEndZone(field.GetNode<MeshInstance3D>("AwayEndZone"), 1);
        Require(field.GetNode<MultiMeshInstance3D>("YardLines").Multimesh.InstanceCount == 19, "Yard line count.");
        Require(field.GetNode<MultiMeshInstance3D>("HashMarks").Multimesh.InstanceCount == 160, "Hash mark count.");
    }

    private static void CheckEndZone(MeshInstance3D zone, int sign)
    {
        Vector2 size = ((PlaneMesh)zone.Mesh).Size;
        Require(size.IsEqualApprox(new Vector2(9.144f, 48.768f)), "End zone dimensions.");
        Require(Near(zone.Position, new Vector3(sign * 50.292f, 0, 0)), "End zone placement.");
    }

    private static bool Near(Vector3 actual, Vector3 expected) => actual.DistanceSquaredTo(expected) < 0.000001f;

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

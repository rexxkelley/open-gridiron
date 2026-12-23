// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>
/// What presenting 22 players costs (<c>--tackle-lab --motion-perf [--count N] [--seed S] [--plain]</c>). Whole real
/// plays go through the shipping view one 60 Hz frame at a time: <c>view</c> is committing and presenting a tick (clip
/// choice, contact directors, tackle solving), <c>frame</c> is everything until the next frame, with the animation
/// players and every skeleton modifier. <c>--plain</c> leaves the simulation's skilled movement off, so another build of
/// the game can be timed on exactly the same plays. It fails when the 95th percentile frame is over budget.
/// </summary>
internal sealed partial class TackleLab
{
    private async Task Perf(string[] args)
    {
        try
        {
            AddField();
            int plays = int.TryParse(Option(args, "--count"), out int n) ? n : 12;
            int seed = int.TryParse(Option(args, "--seed"), out int s) ? s : 500;
            bool plain = args.Contains("--plain", StringComparer.Ordinal);
            string root = PlayOptionsParser.FindPlaysRoot();
            PlayDefinition[] offense = Load("*.offense.json"), defense = Load("*.defense.json");
            var view = new List<double>();
            var frame = new List<double>();
            var bytes = new List<long>();
            var modifiers = new SortedDictionary<string, (double Total, int Calls)>(StringComparer.Ordinal);
            int collections = 0;
            for (int i = -1; i < plays; i++)
            {
                // The first play only warms the code up.
                int number = seed + Math.Max(i, 0);
                TackleLabTape tape = WholePlay(offense[number % offense.Length], defense[number * 7 % defense.Length], (ulong)number, plain);
                this.Load(tape);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GC.Collect();
                int before = GC.CollectionCount(0);
                while (!Finished)
                {
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    Advance(1.0 / 60);
                    double presented = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    // Holding the stances before the snap is not play.
                    if (i >= 0 && _step > 0)
                    {
                        view.Add(presented);
                        frame.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        bytes.Add(GC.GetAllocatedBytesForCurrentThread() - allocated);
                    }
                }

                collections += i >= 0 ? GC.CollectionCount(0) - before : 0;
            }

            // Each modifier by itself, on the poses of one more play.
            this.Load(WholePlay(offense[seed % offense.Length], defense[seed * 7 % defense.Length], (ulong)seed, plain));
            for (int tick = 0; !Finished; tick++)
            {
                Advance(1.0 / 60);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (tick % 20 != 0)
                {
                    continue;
                }

                foreach (Node node in _view.Actors.Values.SelectMany(static actor => actor.Root.FindChildren("*", "SkeletonModifier3D", owned: false)))
                {
                    if (node is SkeletonModifier3D { Active: true } modifier && node.GetScript().Obj is not null)
                    {
                        long start = Stopwatch.GetTimestamp();
                        modifier._ProcessModificationWithDelta(1.0 / 60);
                        (double total, int calls) = modifiers.GetValueOrDefault(node.GetType().Name);
                        modifiers[node.GetType().Name] = (total + Stopwatch.GetElapsedTime(start).TotalMicroseconds, calls + 1);
                    }
                }
            }

            GD.Print($"OPENGRIDIRON_MOTION_PERF plays={plays} frames={frame.Count} players=22 view_ms={Percentiles(view)} frame_ms={Percentiles(frame)} " +
                FormattableString.Invariant($"bytes_per_frame={bytes.Average():F0} gen0={collections}"));
            foreach ((string name, (double total, int calls)) in modifiers)
            {
                GD.Print(FormattableString.Invariant($"OPENGRIDIRON_MOTION_PERF_MODIFIER {name} us_per_rig={total / calls:F1} calls={calls}"));
            }

            // Percentiles leaves the samples sorted. Half a 60 Hz frame, in a debug build, is all this may ever take.
            double slow = frame[(int)(0.95 * (frame.Count - 1))];
            if (slow > BudgetMilliseconds)
            {
                throw new InvalidOperationException(FormattableString.Invariant($"Presenting 22 players took {slow:F2} ms at the 95th percentile."));
            }

            GetTree().Quit(0);

            PlayDefinition[] Load(string pattern) => [.. Directory.GetFiles(root, pattern).Order(StringComparer.Ordinal).Select(PlaybookLoader.LoadFile)];
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private const double BudgetMilliseconds = 8.3;

    private static string Percentiles(List<double> samples)
    {
        samples.Sort();
        double At(double part) => samples[(int)Math.Min(samples.Count - 1, part * samples.Count)];
        return FormattableString.Invariant($"{At(0.5):F2}/{At(0.95):F2}/{At(0.99):F2}/{samples[^1]:F2}(p50/p95/p99/max)");
    }

    internal static TackleLabTape WholePlayForCheck(int number)
    {
        (PlayDefinition[] offense, PlayDefinition[] defense) = Playbook(null);
        return WholePlay(offense[number % offense.Length], defense[number * 7 % defense.Length], (ulong)number, plain: false);
    }

    private static TackleLabTape WholePlay(PlayDefinition offense, PlayDefinition defense, ulong seed, bool plain)
    {
        var options = new PlayOptions(offense, defense, CoverageShell.Man, seed, true, null, false, -20f, 1, true);
        if (!plain)
        {
            options = options with { SkilledMovement = true };
        }

        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot initial = runner.Snapshot;
        var steps = new List<StepResult>();
        while (steps.Count < 900 && (steps.Count == 0 || steps[^1].Snapshot.Contact?.Diagnostics?.RepState != ContactRepState.Ended))
        {
            steps.Add(runner.AdvanceOneTick());
        }

        IReadOnlyDictionary<PlayerId, PlayVisual> visuals = PlayVisuals.Build(options);
        return new TackleLabTape
        {
            Name = $"perf-{offense.Id}-{seed}",
            Initial = initial,
            Steps = steps,
            Configuration = runner.Configuration,
            Profiles = visuals.ToDictionary(static p => p.Key, static p => new ContactPresentationProfile(p.Value.RoleLabel,
                p.Value.Physical.HeightMeters, p.Value.CollisionRadiusMeters, p.Value.Physical.MassKilograms)),
            Physical = visuals.ToDictionary(static p => p.Key, static p => p.Value.Physical),
            Called = options,
            Carrier = new PlayerId(2),
            Tackler = new PlayerId(12),
            AttemptStep = 0,
            DownStep = -1
        };
    }
}

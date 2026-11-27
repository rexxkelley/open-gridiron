// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

/// <summary>
/// M5 practice session: consecutive scripted plays rotating through an offensive and defensive pool, each
/// played by the same assignment-driven authority and summarized headlessly.
/// </summary>
internal static class PracticeCli
{
    private const int MaximumTicks = 700;
    private const string DefaultOffensePool =
        "shotgun-slants,shotgun-verticals,shotgun-levels,shotgun-qb-draw,shotgun-qb-sweep";
    private const string DefaultDefensePool = "cover1,cover2,cover3";
    private const string DefaultPlaysRoot = "content/base/plays";

    public static int Run(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        CliArguments args = CliArguments.Parse(arguments,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--plays", "--seed", "--offense-pool", "--defense-pool", "--plays-root"
            },
            new HashSet<string>(StringComparer.Ordinal));
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("practice accepts options only.");
        }

        int plays = args.Int("--plays", 6, 1, 200);
        ulong seed = args.ULong("--seed", 42);
        string root = args.Optional("--plays-root") ?? DefaultPlaysRoot;
        string[] offensePool = (args.Optional("--offense-pool") ?? DefaultOffensePool).Split(',');
        string[] defensePool = (args.Optional("--defense-pool") ?? DefaultDefensePool).Split(',');
        var definitions = new Dictionary<string, PlayDefinition>(StringComparer.Ordinal);
        PlayDefinition Load(string id, bool offense)
        {
            if (definitions.TryGetValue(id, out PlayDefinition? cached))
            {
                return cached;
            }

            PlayDefinition definition;
            try
            {
                definition = PlaybookLoader.LoadFile(
                    Path.Combine(root, id + (offense ? ".offense.json" : ".defense.json")));
            }
            catch (IOException error)
            {
                throw new CliUsageException($"Playbook fixture '{id}' could not be read: {error.Message}");
            }
            catch (ArgumentException error)
            {
                throw new CliUsageException($"Invalid playbook fixture '{id}': {error.Message}");
            }

            definitions[id] = definition;
            return definition;
        }

        int throws = 0;
        int catches = 0;
        int interceptions = 0;
        int downs = 0;
        int fumbles = 0;
        int runs = 0;
        int passes = 0;
        int totalTicks = 0;
        for (int play = 0; play < plays; play++)
        {
            string offenseId = offensePool[play % offensePool.Length].Trim();
            string defenseId = defensePool[play % defensePool.Length].Trim();
            PlayDefinition offense = Load(offenseId, offense: true);
            PlayDefinition defense = Load(defenseId, offense: false);
            CoverageShell shell = defense.Shell ?? ShellFor(defenseId);
            var options = new PlayOptions(offense, defense, shell, seed + (ulong)play);
            MatchRunner runner;
            try
            {
                runner = PlayDrill.Create(options);
            }
            catch (ArgumentException error)
            {
                throw new CliUsageException($"Invalid play options for '{offenseId}' vs '{defenseId}': {error.Message}");
            }

            using (runner)
            {
                bool ended = false;
                int ticks = 0;
                for (int tick = 0; tick < MaximumTicks; tick++)
                {
                    StepResult step = runner.AdvanceOneTick();
                    ticks++;
                    throws += step.Events.Count(static fact => fact.Kind == SimulationEventKind.PassReleased);
                    catches += step.Events.Count(static fact =>
                        fact.Kind is SimulationEventKind.CatchCompleted);
                    interceptions += step.Events.Count(static fact => fact.Kind == SimulationEventKind.Interception);
                    downs += step.Events.Count(static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                    fumbles += step.Events.Count(static fact => fact.Kind == SimulationEventKind.FumbleForced);
                    if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                    {
                        ended = true;
                        break;
                    }
                }

                totalTicks += ticks;
                bool runPlay = offense.Kind == PlayKind.Run;
                if (runPlay)
                {
                    runs++;
                }
                else
                {
                    passes++;
                }

                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"PRACTICE_PLAY n={play} offense={offenseId} defense={defenseId} kind={offense.Kind} " +
                    $"decision={runner.Snapshot.Intelligence?.BallDecision} ticks={ticks} ended={ended}"));
                if (!ended)
                {
                    stdout.WriteLine($"PRACTICE_FAILED play={play} did not terminate within {MaximumTicks} ticks.");
                    return CliExitCodes.VerificationFailed;
                }
            }
        }

        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"PRACTICE_SESSION_OK plays={plays} pass_plays={passes} run_plays={runs} throws={throws} " +
            $"catches={catches} interceptions={interceptions} downs={downs} fumbles={fumbles} ticks={totalTicks}"));
        return CliExitCodes.Success;
    }

    private static CoverageShell ShellFor(string defenseId) => defenseId switch
    {
        "cover2" => CoverageShell.Cover2,
        "cover3" => CoverageShell.Cover3,
        _ => CoverageShell.Man
    };
}

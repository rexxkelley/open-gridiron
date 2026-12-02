// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation;
using OpenGridiron.Simulation.Content;

namespace OpenGridiron.Cli;

public static class Program
{
    public static int Main(string[] args) =>
        CliApplication.Run(args, Console.Out, Console.Error);
}

public static class CliApplication
{
    private const string ResultFormat = "opengridiron.cli-result";
    private const int ResultFormatVersion = 1;

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "The CLI is a process boundary and maps unexpected failures to a stable exit code.")]
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 0 || (args.Length == 1 && args[0] is "--smoke" or "smoke"))
        {
            stdout.WriteLine($"OPENGRIDIRON_CLI_SMOKE_OK: {SimulationRuntimeInfo.GetStatusSummary()}");
            return CliExitCodes.Success;
        }

        if (args.Length == 1 && args[0] is "--version" or "-v")
        {
            stdout.WriteLine($"{BootstrapMetadata.ProductName} {BootstrapMetadata.BaselineVersion}");
            return CliExitCodes.Success;
        }

        if (args.Length == 1 && args[0] is "--help" or "-h" or "help")
        {
            WriteHelp(stdout);
            return CliExitCodes.Success;
        }

        try
        {
            return Execute(args, stdout, stderr);
        }
        catch (CliUsageException exception)
        {
            stderr.WriteLine($"error: {exception.Message}");
            stderr.WriteLine("Run with --help for usage.");
            return CliExitCodes.UsageError;
        }
        catch (CliMalformedInputException exception)
        {
            stderr.WriteLine($"malformed input: {exception.Message}");
            return CliExitCodes.MalformedInput;
        }
        catch (CliIncompatibleException exception)
        {
            stderr.WriteLine($"incompatible: {exception.Message}");
            return CliExitCodes.Incompatible;
        }
        catch (Exception exception)
        {
            stderr.WriteLine($"internal error: {exception.GetType().Name}: {exception.Message}");
            return CliExitCodes.InternalError;
        }
    }

    private static int Execute(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string command = args[0].ToLowerInvariant();
        string[] rest = args[1..];
        if (rest.Any(static token => token is "--help" or "-h"))
        {
            WriteHelp(stdout);
            return CliExitCodes.Success;
        }

        return command switch
        {
            "simulate" => RunSimulate(rest, stdout),
            "record" => RunRecord(rest, stdout),
            "replay" => RunReplay(rest, stdout, stderr, "replay"),
            "verify" => RunReplay(rest, stdout, stderr, "verify"),
            "inspect" => RunInspect(rest, stdout),
            "benchmark" => RunBenchmark(rest, stdout),
            "golden" => GoldenCli.Run(rest, stdout, stderr),
            "passing" => PassingCli.Demo(rest, stdout),
            "passing-verify" => PassingCli.Verify(rest, stdout, stderr),
            "contact" => ContactCli.Demo(rest, stdout),
            "contact-verify" => ContactCli.Verify(rest, stdout, stderr),
            "play" => PlayCli.Demo(rest, stdout),
            "play-verify" => PlayCli.Verify(rest, stdout, stderr),
            "practice" => PracticeCli.Run(rest, stdout),
            "calibrate" => CalibrateCli.Run(rest, stdout),
            "exhibition" => ExhibitionCli.Run(rest, stdout),
            "exhibition-batch" => ExhibitionCli.RunBatch(rest, stdout),
            "exhibition-replay" => ExhibitionCli.RunReplay(rest, stdout),
            _ when command.StartsWith("--", StringComparison.Ordinal) =>
                throw new CliUsageException($"Unknown arguments: {string.Join(' ', args)}"),
            _ => throw new CliUsageException($"Unknown command '{args[0]}'.")
        };
    }

    private static int RunSimulate(IReadOnlyList<string> args, TextWriter stdout)
    {
        CliArguments parsed = CliArguments.Parse(
            args,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--scenario", "--content", "--players", "--ticks", "--match-id", "--seed",
                "--outcomes-seed", "--intelligence-seed", "--world-generation-seed", "--tick-rate",
                "--build-id", "--environment-id", "--output"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--json" });

        string? scenarioPath = parsed.Optional("--scenario");
        DrillScenario scenario;
        if (scenarioPath is not null)
        {
            RejectMixedScenarioOptions(parsed);
            scenario = ScenarioLoader.Load(scenarioPath);
        }
        else
        {
            if (parsed.Has("--content"))
            {
                throw new CliUsageException("--content requires --scenario.");
            }

            ulong seed = parsed.ULong("--seed", 42);
            scenario = ScenarioLoader.CreateDefault(
                parsed.Int("--players", 22, 1, ScenarioLoader.MaximumPlayers),
                parsed.Int("--ticks", 120, 0, ScenarioLoader.MaximumTicks),
                parsed.Int("--match-id", 17, 1, int.MaxValue),
                parsed.ULong("--outcomes-seed", seed),
                parsed.ULong("--intelligence-seed", seed),
                parsed.ULong("--world-generation-seed", seed),
                parsed.Int("--tick-rate", SimulationConfiguration.DefaultTickRateHz, 1,
                    SimulationConfiguration.MaximumTickRateHz));
        }

        string buildId = Identity(parsed, "--build-id", CliIdentity.DefaultBuildId);
        string environmentId = Identity(parsed, "--environment-id", CliIdentity.DefaultEnvironmentId);
        DrillExecution execution = DrillSession.Run(scenario, buildId, environmentId,
            parsed.Optional("--content") is { } packPath ? ContentInput.Load(packPath) : null);
        RecordingDocument recording = execution.Recording;
        var result = new CliResult
        {
            Format = ResultFormat,
            FormatVersion = ResultFormatVersion,
            Command = "simulate",
            Ok = true,
            Scenario = scenario.Name,
            PlayerCount = scenario.PlayerCount,
            Ticks = scenario.Ticks,
            FinalTick = execution.FinalTick,
            TickZeroHash = recording.InitialHash,
            FinalHash = recording.FinalHash,
            AppliedCommandCount = execution.AppliedCommandCount,
            EventCount = execution.EventCount,
            Metadata = recording.Metadata,
            FinalSnapshot = recording.FinalSnapshot
        };

        bool json = parsed.Has("--json");
        EmitResult(result, json, parsed.Optional("--output"), stdout);
        if (!json)
        {
            stdout.WriteLine(
                $"SIMULATE OK scenario={scenario.Name} players={scenario.PlayerCount} ticks={scenario.Ticks} " +
                $"tickZero={recording.InitialHash} final={recording.FinalHash}");
        }

        return CliExitCodes.Success;
    }

    private static int RunRecord(IReadOnlyList<string> args, TextWriter stdout)
    {
        CliArguments parsed = CliArguments.Parse(
            args,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--scenario", "--content", "--output", "--build-id", "--environment-id"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--json" });

        string scenarioPath = parsed.Require("--scenario");
        string outputPath = parsed.Require("--output");
        DrillScenario scenario = ScenarioLoader.Load(scenarioPath);
        string buildId = Identity(parsed, "--build-id", CliIdentity.DefaultBuildId);
        string environmentId = Identity(parsed, "--environment-id", CliIdentity.DefaultEnvironmentId);
        DrillExecution execution = DrillSession.Run(scenario, buildId, environmentId,
            parsed.Optional("--content") is { } packPath ? ContentInput.Load(packPath) : null);
        int bytes = RecordingCodec.Write(outputPath, execution.Recording);

        bool json = parsed.Has("--json");
        var result = new CliResult
        {
            Format = ResultFormat,
            FormatVersion = ResultFormatVersion,
            Command = "record",
            Ok = true,
            Scenario = scenario.Name,
            Recording = outputPath,
            PlayerCount = scenario.PlayerCount,
            Ticks = scenario.Ticks,
            FinalTick = execution.FinalTick,
            TickZeroHash = execution.Recording.InitialHash,
            FinalHash = execution.Recording.FinalHash,
            AppliedCommandCount = execution.AppliedCommandCount,
            EventCount = execution.EventCount,
            Metadata = execution.Recording.Metadata,
            FinalSnapshot = execution.Recording.FinalSnapshot
        };

        if (json)
        {
            stdout.WriteLine(CliJson.SerializeResult(result));
        }
        else
        {
            stdout.WriteLine(
                $"RECORDED path={outputPath} bytes={bytes} players={scenario.PlayerCount} ticks={scenario.Ticks} " +
                $"tickZero={execution.Recording.InitialHash} final={execution.Recording.FinalHash}");
        }

        return CliExitCodes.Success;
    }

    private static int RunReplay(
        IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr, string command)
    {
        CliArguments parsed = CliArguments.Parse(
            args,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--expected-hash", "--content", "--build-id", "--environment-id"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--json" });

        string path = parsed.SinglePositional(command);
        string? expectedHash = parsed.Optional("--expected-hash");
        if (expectedHash is not null && !IsHash(expectedHash))
        {
            throw new CliUsageException("--expected-hash must be 64 lowercase hexadecimal digits.");
        }

        RecordingDocument recording = RecordingCodec.Read(path);
        string buildId = Identity(parsed, "--build-id", CliIdentity.DefaultBuildId);
        string environmentId = Identity(parsed, "--environment-id", CliIdentity.DefaultEnvironmentId);
        ResolvedContentPack? pack = parsed.Optional("--content") is { } packPath ? ContentInput.Load(packPath) : null;
        ReplayVerdict verdict = ReplayVerifier.Verify(path, recording, buildId, environmentId, expectedHash, pack);

        var result = new CliResult
        {
            Format = ResultFormat,
            FormatVersion = ResultFormatVersion,
            Command = command,
            Ok = verdict.Ok,
            Scenario = recording.Scenario,
            Recording = path,
            PlayerCount = verdict.PlayerCount,
            Ticks = recording.Ticks.Count,
            FinalTick = verdict.FinalSnapshot.Tick,
            TickZeroHash = recording.InitialHash,
            FinalHash = verdict.FinalHash,
            AppliedCommandCount = verdict.AppliedCommandCount,
            EventCount = verdict.EventCount,
            TicksVerified = verdict.TicksVerified,
            ExpectedHash = expectedHash,
            Verified = verdict.Ok,
            Failure = verdict.Failure,
            Metadata = verdict.Metadata,
            FinalSnapshot = verdict.FinalSnapshot
        };

        EmitResult(result, parsed.Has("--json"), null, stdout);
        if (!verdict.Ok)
        {
            stderr.WriteLine($"{command.ToUpperInvariant()} FAILED: {verdict.Failure}");
            return CliExitCodes.VerificationFailed;
        }

        if (!parsed.Has("--json"))
        {
            string expectation = expectedHash is null ? string.Empty : $" expected={expectedHash}";
            stdout.WriteLine(
                $"{command.ToUpperInvariant()} OK recording={path} ticks={recording.Ticks.Count} " +
                $"finalHash={verdict.FinalHash}{expectation}");
        }

        return CliExitCodes.Success;
    }

    private static int RunInspect(IReadOnlyList<string> args, TextWriter stdout)
    {
        CliArguments parsed = CliArguments.Parse(
            args,
            new HashSet<string>(StringComparer.Ordinal) { "--build-id", "--environment-id" },
            new HashSet<string>(StringComparer.Ordinal) { "--json" });

        string path = parsed.SinglePositional("inspect");
        RecordingDocument recording = RecordingCodec.Read(path);
        string buildId = Identity(parsed, "--build-id", CliIdentity.DefaultBuildId);
        string environmentId = Identity(parsed, "--environment-id", CliIdentity.DefaultEnvironmentId);
        bool compatible = RecordingCodec.IsCompatible(recording, buildId, environmentId, out string? reason);
        int applied = recording.Ticks.Sum(static tick => tick.AppliedCommands.Count);
        int events = recording.Ticks.Sum(static tick => tick.Events.Count);

        var result = new CliResult
        {
            Format = ResultFormat,
            FormatVersion = ResultFormatVersion,
            Command = "inspect",
            Ok = true,
            Scenario = recording.Scenario,
            Recording = path,
            CompatibleWithCurrent = compatible,
            Incompatibility = reason,
            PlayerCount = recording.Initialization.PlayerCount,
            Ticks = recording.Ticks.Count,
            FinalTick = recording.FinalSnapshot.Tick,
            TickZeroHash = recording.InitialHash,
            FinalHash = recording.FinalHash,
            AppliedCommandCount = applied,
            EventCount = events,
            TicksVerified = 0,
            Metadata = recording.Metadata,
            FinalSnapshot = recording.FinalSnapshot
        };

        if (parsed.Has("--json"))
        {
            stdout.WriteLine(CliJson.SerializeResult(result));
            return CliExitCodes.Success;
        }

        stdout.WriteLine($"REPLAY INSPECT {path}");
        stdout.WriteLine($"format={recording.Format} version={recording.FormatVersion} scenario={recording.Scenario}");
        stdout.WriteLine($"players={recording.Initialization.PlayerCount} ticks={recording.Ticks.Count} " +
            $"contentPack={recording.Initialization.ContentPackId}");
        stdout.WriteLine($"match={recording.Metadata.MatchId} rate={recording.Metadata.Configuration.TickRateHz}Hz " +
            $"build={recording.Metadata.BuildId} environment={recording.Metadata.EnvironmentId}");
        stdout.WriteLine($"seeds=({recording.Metadata.Seeds.Outcomes},{recording.Metadata.Seeds.Intelligence}," +
            $"{recording.Metadata.Seeds.WorldGeneration}) commands={applied} events={events}");
        stdout.WriteLine($"tickZero={recording.InitialHash}");
        stdout.WriteLine($"finalTick={recording.FinalSnapshot.Tick} final={recording.FinalHash}");
        stdout.WriteLine($"compatibleWithCurrent={compatible}");
        if (!compatible)
        {
            stdout.WriteLine($"incompatibility={reason}");
        }

        return CliExitCodes.Success;
    }

    private static int RunBenchmark(IReadOnlyList<string> args, TextWriter stdout)
    {
        CliArguments parsed = CliArguments.Parse(
            args,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--players", "--ticks", "--warmup", "--seed",
                "--outcomes-seed", "--intelligence-seed", "--world-generation-seed"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--json" });

        if (parsed.Positionals.Count != 0)
        {
            throw new CliUsageException("Command 'benchmark' does not accept file arguments.");
        }

        ulong seed = parsed.ULong("--seed", 42);
        BenchmarkMeasurement measurement = DrillBenchmark.Run(
            parsed.Int("--players", 22, 1, ScenarioLoader.MaximumPlayers),
            parsed.Int("--ticks", 10_000, 1, 1_000_000),
            parsed.Int("--warmup", 2_000, 0, 1_000_000),
            parsed.ULong("--outcomes-seed", seed),
            parsed.ULong("--intelligence-seed", seed),
            parsed.ULong("--world-generation-seed", seed));

        if (parsed.Has("--json"))
        {
            var result = new BenchmarkResult
            {
                Format = "opengridiron.cli-benchmark",
                FormatVersion = ResultFormatVersion,
                Command = "benchmark",
                Ok = true,
                PlayerCount = measurement.PlayerCount,
                Ticks = measurement.Ticks,
                WarmupTicks = measurement.WarmupTicks,
                Seeds = measurement.Seeds,
                WallMilliseconds = measurement.WallMilliseconds,
                TicksPerSecond = measurement.TicksPerSecond,
                P50Microseconds = measurement.P50Microseconds,
                P95Microseconds = measurement.P95Microseconds,
                P99Microseconds = measurement.P99Microseconds,
                AllocatedBytes = measurement.AllocatedBytes,
                BytesPerTick = measurement.BytesPerTick,
                FinalTick = measurement.FinalTick,
                FinalHash = measurement.FinalHash
            };
            stdout.WriteLine(CliJson.SerializeResult(result));
        }
        else
        {
            stdout.WriteLine(DrillBenchmark.FormatHuman(measurement));
        }

        return CliExitCodes.Success;
    }

    private static void RejectMixedScenarioOptions(CliArguments parsed)
    {
        string[] structural =
        [
            "--players", "--ticks", "--match-id", "--seed", "--outcomes-seed",
            "--intelligence-seed", "--world-generation-seed", "--tick-rate"
        ];
        foreach (string option in structural)
        {
            if (parsed.Has(option))
            {
                throw new CliUsageException(
                    $"Option '{option}' cannot be combined with '--scenario'; the scenario declares it.");
            }
        }
    }

    private static string Identity(CliArguments parsed, string option, string fallback)
    {
        string value = parsed.Optional(option) ?? fallback;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256)
        {
            throw new CliUsageException($"Option '{option}' must contain 1 to 256 characters.");
        }

        return value;
    }

    private static bool IsHash(string value) =>
        value.Length == 64 && value.All(char.IsAsciiHexDigitLower);

    private static void EmitResult(CliResult result, bool json, string? outputPath, TextWriter stdout)
    {
        string text = CliJson.SerializeResult(result);
        if (json)
        {
            stdout.WriteLine(text);
        }

        if (outputPath is not null)
        {
            BoundedFile.WriteAtomic(outputPath, Encoding.UTF8.GetBytes(text + Environment.NewLine));
        }
    }

    private static void WriteHelp(TextWriter stdout)
    {
        stdout.WriteLine("OpenGridiron CLI (M0-05 headless drill and replay)");
        stdout.WriteLine("Usage:");
        stdout.WriteLine("  OpenGridiron.Cli [--smoke]");
        stdout.WriteLine("  OpenGridiron.Cli simulate [--scenario <path>] [--players N] [--ticks N] [--seed N]");
        stdout.WriteLine("                             [--output <result.json>] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli record --scenario <path> --output <recording.json> [--json]");
        stdout.WriteLine("  OpenGridiron.Cli replay <recording.json> [--expected-hash <sha256>] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli verify <recording.json> [--expected-hash <sha256>] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli inspect <recording.json> [--json]");
        stdout.WriteLine("  OpenGridiron.Cli benchmark [--players N] [--ticks N] [--warmup N] [--seed N] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli golden --corpus FILE --out DIR --source-commit SHA [--plays-root DIR]");
        stdout.WriteLine("  OpenGridiron.Cli golden --bench --corpus FILE [--plays-root DIR] (Release)");
        stdout.WriteLine("  OpenGridiron.Cli passing [--snap Shotgun|UnderCenter] [--route Slant] [--style Touch|Bullet|Lob] [--seed N] [--target 3|4|5] [--throw-tick N] [--moving] [--unreachable] [--output FILE] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli passing-verify FILE [--json]");
        stdout.WriteLine("  OpenGridiron.Cli contact [--drill open-field|line-battle|contested|carrier-contact] [--seed N] [--defenders N] [--blockers N] [--angle DEG] [--carrier-speed PCT] [--output FILE] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli contact-verify FILE [--json]");
        stdout.WriteLine("  OpenGridiron.Cli play [--offense shotgun-slants|shotgun-verticals] [--defense cover1|cover2|cover3] [--shell man|cover2|cover3] [--seed N] [--plays-root DIR] [--output FILE] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli play-verify FILE [--json]");
        stdout.WriteLine("  OpenGridiron.Cli practice [--plays N] [--seed N] [--offense-pool a,b,c] [--defense-pool x,y,z] [--plays-root DIR]");
        stdout.WriteLine("  OpenGridiron.Cli calibrate [--seeds N] [--base-seed N] [--offense-pool a,b,c] [--defense-pool x,y,z] [--plays-root DIR] [--output FILE] [--json]");
        stdout.WriteLine("  OpenGridiron.Cli exhibition [--home ID] [--away ID] [--seed N] [--quarter-seconds N] [--coach baseline|situational] [--no-ot] [--summary] [--json FILE]");
        stdout.WriteLine("  OpenGridiron.Cli exhibition-batch [--games N] [--seed-start N] [--quarter-seconds N] [--parallel N] [--coach baseline|situational] [--json FILE]");
        stdout.WriteLine("  OpenGridiron.Cli exhibition-replay [--home ID] [--away ID] [--seed N] [--quarter-seconds N] [--coach baseline|situational]");
        stdout.WriteLine("  OpenGridiron.Cli --version | --help");
        stdout.WriteLine("Use --content <pack-directory> with a scenario or to verify a recording against an installed pack.");
        stdout.WriteLine("Replay commands accept --build-id and --environment-id for controlled fixture reproduction.");
        stdout.WriteLine("Exit codes: 0 success, 1 verification failure, 2 usage, 3 malformed/corrupt input,");
        stdout.WriteLine("            4 incompatible version/build/environment, 5 internal error.");
    }
}

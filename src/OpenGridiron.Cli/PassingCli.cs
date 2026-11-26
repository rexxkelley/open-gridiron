// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Cli;

internal static class PassingCli
{
    private const string TapeFormat = "opengridiron.passing-replay";
    private const int TapeVersion = 1;
    private const int MaximumTicks = 900;
    private static readonly JsonSerializerOptions Json = new(CliJson.InputOptions) { IncludeFields = true };

    public static int Demo(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        CliArguments args = CliArguments.Parse(arguments,
            new HashSet<string>(StringComparer.Ordinal) { "--snap", "--route", "--style", "--seed", "--target", "--throw-tick", "--output" },
            new HashSet<string>(StringComparer.Ordinal) { "--moving", "--unreachable", "--json" });
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("passing accepts options only.");
        }

        var options = new PassingOptions(ReadEnum(args, "--snap", SnapStyle.Shotgun),
            ReadEnum(args, "--route", RouteKind.Slant), args.ULong("--seed", 42));
        PassStyle style = ReadEnum(args, "--style", PassStyle.Touch);
        int throwTick = args.Int("--throw-tick", 48, 18, 480);
        var target = new PlayerId(args.Int("--target", 3, 3, 5));
        using MatchRunner match = PassingDrill.Create(options);
        string initial = match.ComputeStateHash();
        var ticks = new List<PassingTapeTick>();
        long sequence = 0;
        for (int tick = 1; tick <= MaximumTicks; tick++)
        {
            BallIntent action = default;
            if (tick == 1)
            {
                action = BallIntent.Snap;
            }
            else if (tick == throwTick)
            {
                action = args.Has("--unreachable")
                    ? new BallIntent(BallActionKind.Pass, null, style, TargetMeters: new Vector3(-54, 24, 3.9f))
                    : new BallIntent(BallActionKind.Pass, target, style);
            }

            MoveIntent move = args.Has("--moving") && tick <= throwTick + 12 &&
                match.Snapshot.Passing!.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing or BallPhase.InFlight
                ? new MoveIntent(-0.35f, 0.55f, false, true)
                : default;
            if (action != default || move != default)
            {
                var command = new CommandEnvelope(ContractVersion.Current, match.Snapshot.MatchId, PassingDrill.Controller,
                    ++sequence, new SimulationTick(tick), PassingDrill.QuarterbackId, move, action);
                CommandReceipt receipt = match.Submit(PassingDrill.Controller, command);
                if (!receipt.IsScheduled)
                {
                    throw new CliUsageException($"Practice input at tick {tick} rejected: {receipt.Rejection}.");
                }
            }

            StepResult step = match.AdvanceOneTick();
            ticks.Add(new PassingTapeTick(step.AppliedCommands.ToArray(), step.Events.ToArray(), match.ComputeStateHash()));
            if (step.Snapshot.Passing!.Diagnostics.Outcome != PassOutcome.None)
            {
                break;
            }
        }

        var tape = new PassingTape(TapeFormat, TapeVersion, CliIdentity.DefaultBuildId, CliIdentity.DefaultEnvironmentId,
            options, initial, ticks.ToArray());
        if (args.Optional("--output") is { } path)
        {
            BoundedFile.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(tape, Json));
        }

        Print(stdout, match.Snapshot.Passing!.Diagnostics, tape, args.Has("--json"), verified: false);
        return match.Snapshot.Passing!.Diagnostics.Outcome != PassOutcome.None
            ? CliExitCodes.Success
            : CliExitCodes.VerificationFailed;
    }

    public static int Verify(IReadOnlyList<string> arguments, TextWriter stdout, TextWriter stderr)
    {
        CliArguments args = CliArguments.Parse(arguments, new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal) { "--json" });
        byte[] bytes = BoundedFile.Read(args.SinglePositional("passing-verify"), 6 * 1024 * 1024, "passing replay");
        PassingTape tape;
        try
        {
            tape = JsonSerializer.Deserialize<PassingTape>(bytes, Json) ??
                throw new CliMalformedInputException("Passing replay is empty.");
        }
        catch (JsonException error)
        {
            throw new CliMalformedInputException($"Invalid passing replay: {error.Message}", error);
        }

        if (tape.Format != TapeFormat || tape.Version != TapeVersion ||
            tape.Build != CliIdentity.DefaultBuildId || tape.Environment != CliIdentity.DefaultEnvironmentId)
        {
            throw new CliIncompatibleException("Passing replay format, version, build or environment is incompatible.");
        }

        if (tape.Options is null || !IsHash(tape.InitialHash) || tape.Ticks is not { Length: > 0 and <= MaximumTicks })
        {
            throw new CliMalformedInputException("Invalid passing replay header or tick count.");
        }

        try
        {
            using MatchRunner runner = PassingDrill.Create(tape.Options);
            if (runner.ComputeStateHash() != tape.InitialHash)
            {
                stderr.WriteLine("Passing replay diverged at initialization.");
                return CliExitCodes.VerificationFailed;
            }

            var seenSequences = new HashSet<long>();
            for (int i = 0; i < tape.Ticks.Length; i++)
            {
                PassingTapeTick tick = tape.Ticks[i];
                if (tick is null || tick.Applied is not { Length: <= 1 } ||
                    tick.Events is not { Length: <= 8 } || !IsHash(tick.Hash))
                {
                    throw new CliMalformedInputException($"Invalid passing replay tick {i + 1}.");
                }

                if (tick.Applied.Length == 1)
                {
                    CommandEnvelope command = tick.Applied[0];
                    if (!seenSequences.Add(command.Sequence))
                    {
                        throw new CliMalformedInputException($"Repeated practice sequence at tick {i + 1}.");
                    }
                }

                StepResult result = runner.AdvanceReplayTick(tick.Applied);
                if (!result.Events.SequenceEqual(tick.Events) || runner.ComputeStateHash() != tick.Hash)
                {
                    stderr.WriteLine($"Passing replay diverged at tick {i + 1}.");
                    return CliExitCodes.VerificationFailed;
                }
            }

            Print(stdout, runner.Snapshot.Passing!.Diagnostics, tape, args.Has("--json"), verified: true);
            return CliExitCodes.Success;
        }
        catch (ArgumentException error)
        {
            throw new CliMalformedInputException($"Invalid passing scenario or intent: {error.Message}", error);
        }
    }

    private static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);

    private static T ReadEnum<T>(CliArguments args, string name, T fallback) where T : struct, Enum
    {
        string? supplied = args.Optional(name);
        if (supplied is null)
        {
            return fallback;
        }

        if (!Enum.GetNames<T>().Any(value => string.Equals(value, supplied, StringComparison.OrdinalIgnoreCase)))
        {
            throw new CliUsageException($"Unknown {name} value '{supplied}'.");
        }

        return Enum.Parse<T>(supplied, ignoreCase: true);
    }

    private static void Print(TextWriter stdout, PassDiagnostics details, PassingTape tape, bool json, bool verified)
    {
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                verified,
                ticks = tape.Ticks.Length,
                finalHash = tape.Ticks[^1].Hash,
                outcome = details.Outcome.ToString(),
                reason = details.Reason.ToString(),
                style = details.Style.ToString(),
                details.ThrowDistanceMeters,
                details.FlightSeconds,
                details.ClosestApproachMeters,
                details.ReleaseVelocityMetersPerSecond,
                details.AimReachable
            }, Json));
            return;
        }

        string marker = verified ? "PASSING_VERIFY_OK" : "PASSING_REP";
        stdout.WriteLine(FormattableString.Invariant(
            $"{marker} outcome={details.Outcome} reason={details.Reason} style={details.Style} distance_m={details.ThrowDistanceMeters:F2} flight_s={details.FlightSeconds:F3} ticks={tape.Ticks.Length} sha256={tape.Ticks[^1].Hash}"));
    }

    private sealed record PassingTape(string Format, int Version, string Build, string Environment,
        PassingOptions Options, string InitialHash, PassingTapeTick[] Ticks);

    private sealed record PassingTapeTick(CommandEnvelope[] Applied, SimulationEvent[] Events, string Hash);
}

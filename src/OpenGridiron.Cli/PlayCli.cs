// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

internal static class PlayCli
{
    private const string TapeFormat = "opengridiron.play-replay";
    private const int TapeVersion = 1;
    private const int MaximumTicks = 900;
    private const string DefaultPlaysRoot = "content/base/plays";
    private static readonly JsonSerializerOptions Json = new(CliJson.InputOptions) { IncludeFields = true };

    public static int Demo(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        CliArguments args = CliArguments.Parse(arguments,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--offense", "--defense", "--shell", "--seed", "--plays-root", "--output", "--hash", "--format"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--json" });
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("play accepts options only.");
        }

        PlayOptions options = ResolveOptions(args);
        using MatchRunner match = CreateMatch(options);
        string initial = match.ComputeStateHash();
        var ticks = new List<PlayTapeTick>();
        for (int tick = 1; tick <= MaximumTicks; tick++)
        {
            StepResult step = match.AdvanceOneTick();
            ticks.Add(new PlayTapeTick(step.AppliedCommands.ToArray(), step.Events.ToArray(),
                match.ComputeStateHash()));
            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        var tape = new PlayTape(TapeFormat, TapeVersion, CliIdentity.DefaultBuildId,
            CliIdentity.DefaultEnvironmentId, options, initial, ticks.ToArray());
        if (args.Optional("--output") is { } path)
        {
            BoundedFile.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(tape, Json));
        }

        Print(stdout, match.Snapshot, tape, args.Has("--json"), verified: false);
        return ticks[^1].Events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded)
            ? CliExitCodes.Success
            : CliExitCodes.VerificationFailed;
    }

    public static int Verify(IReadOnlyList<string> arguments, TextWriter stdout, TextWriter stderr)
    {
        CliArguments args = CliArguments.Parse(arguments, new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal) { "--json" });
        byte[] bytes = BoundedFile.Read(args.SinglePositional("play-verify"), 8 * 1024 * 1024, "play replay");
        PlayTape tape;
        try
        {
            tape = JsonSerializer.Deserialize<PlayTape>(bytes, Json) ??
                throw new CliMalformedInputException("Play replay is empty.");
        }
        catch (JsonException error)
        {
            throw new CliMalformedInputException($"Invalid play replay: {error.Message}", error);
        }

        if (tape.Format != TapeFormat || tape.Version != TapeVersion ||
            tape.Build != CliIdentity.DefaultBuildId || tape.Environment != CliIdentity.DefaultEnvironmentId)
        {
            throw new CliIncompatibleException("Play replay format, version, build or environment is incompatible.");
        }

        if (tape.Options is null || !IsHash(tape.InitialHash) || tape.Ticks is not { Length: > 0 and <= MaximumTicks })
        {
            throw new CliMalformedInputException("Invalid play replay header or tick count.");
        }

        int endedEvents = 0;
        int endedTick = -1;
        for (int i = 0; i < tape.Ticks.Length; i++)
        {
            if (tape.Ticks[i] is { Events: { } events } &&
                events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
            {
                endedEvents++;
                endedTick = i;
            }
        }

        if (endedEvents != 1 || endedTick != tape.Ticks.Length - 1)
        {
            stderr.WriteLine("Play replay is not a complete repetition: expected exactly one terminal rep end on the final tick.");
            return CliExitCodes.VerificationFailed;
        }

        try
        {
            using MatchRunner runner = CreateMatch(tape.Options);
            if (runner.ComputeStateHash() != tape.InitialHash)
            {
                stderr.WriteLine("Play replay diverged at initialization.");
                return CliExitCodes.VerificationFailed;
            }

            for (int i = 0; i < tape.Ticks.Length; i++)
            {
                PlayTapeTick tick = tape.Ticks[i];
                if (tick is null || tick.Applied is not { Length: <= 22 } ||
                    tick.Events is not { Length: <= 64 } || !IsHash(tick.Hash))
                {
                    throw new CliMalformedInputException($"Invalid play replay tick {i + 1}.");
                }

                StepResult result = runner.AdvanceReplayTick(tick.Applied);
                if (!result.Events.SequenceEqual(tick.Events) || runner.ComputeStateHash() != tick.Hash)
                {
                    stderr.WriteLine($"Play replay diverged at tick {i + 1}.");
                    return CliExitCodes.VerificationFailed;
                }
            }

            Print(stdout, runner.Snapshot, tape, args.Has("--json"), verified: true);
            return CliExitCodes.Success;
        }
        catch (ArgumentException error)
        {
            throw new CliMalformedInputException($"Invalid play scenario: {error.Message}", error);
        }
    }

    private static PlayOptions ResolveOptions(CliArguments args)
    {
        string root = args.Optional("--plays-root") ?? DefaultPlaysRoot;
        CoverageShell shell = ReadShell(args, "--shell");
        string offenseId = args.Optional("--offense") ?? "shotgun-slants";
        string defenseId = args.Optional("--defense") ?? shell switch
        {
            CoverageShell.Cover2 => "cover2",
            CoverageShell.Cover3 => "cover3",
            _ => "cover1"
        };
        PlayDefinition offense;
        PlayDefinition defense;
        try
        {
            offense = PlaybookLoader.LoadFile(Path.Combine(root, offenseId + ".offense.json"));
            defense = OpenGridiron.Simulation.Intelligence.Coverage.CoveragePlaybook.Find(defenseId)
                ?? PlaybookLoader.LoadFile(Path.Combine(root, defenseId + ".defense.json"));
        }
        catch (IOException error)
        {
            throw new CliUsageException($"Playbook fixture could not be read: {error.Message}");
        }
        catch (ArgumentException error)
        {
            throw new CliUsageException($"Invalid playbook fixture: {error.Message}");
        }

        ScrimmageFieldFormat format;
        float ballY;
        try
        {
            format = FieldLayout.ParseScrimmageFormat(args.Optional("--format") ?? "pro");
            ballY = FieldLayout.ForScrimmage(format).HashSpotYMeters(args.Optional("--hash") ?? "middle");
        }
        catch (ArgumentException error)
        {
            throw new CliUsageException(error.Message);
        }

        // An explicit hash spot is a midfield full-field scrimmage; the default keeps the centered drill unchanged.
        return new PlayOptions(offense, defense, shell, args.ULong("--seed", 42))
        { BallSpotYMeters = ballY, FieldFormat = format };
    }

    private static CoverageShell ReadShell(CliArguments args, string name) => args.Optional(name) switch
    {
        null or "man" => CoverageShell.Man,
        "cover2" => CoverageShell.Cover2,
        "cover3" => CoverageShell.Cover3,
        _ => throw new CliUsageException($"Unknown {name} value '{args.Optional(name)}'. Use man, cover2 or cover3.")
    };

    private static MatchRunner CreateMatch(PlayOptions options)
    {
        try
        {
            return PlayDrill.Create(options);
        }
        catch (ArgumentException error)
        {
            throw new CliUsageException($"Invalid play options: {error.Message}");
        }
    }

    private static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);

    private static void Print(TextWriter stdout, MatchSnapshot snapshot, PlayTape tape, bool json, bool verified)
    {
        DecisionTrace decision = snapshot.Intelligence?.BallDecision ?? DecisionTrace.None;
        PlayerId? target = snapshot.Passing?.Diagnostics.Target;
        SimulationEventKind outcome = SimulationEventKind.PracticeRepEnded;
        for (int i = tape.Ticks.Length - 1; i >= 0; i--)
        {
            SimulationEventKind found = SimulationEventKind.PracticeRepEnded;
            foreach (SimulationEvent fact in tape.Ticks[i].Events)
            {
                if (fact.Kind is SimulationEventKind.CatchCompleted or SimulationEventKind.Interception
                    or SimulationEventKind.CarrierDowned or SimulationEventKind.BallOut
                    or SimulationEventKind.BallRecovered or SimulationEventKind.CatchFailed)
                {
                    found = fact.Kind;
                }
            }

            if (found != SimulationEventKind.PracticeRepEnded)
            {
                outcome = found;
                break;
            }
        }

        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                verified,
                ticks = tape.Ticks.Length,
                finalHash = tape.Ticks[^1].Hash,
                decision = decision.ToString(),
                target = target?.Value,
                outcome = outcome.ToString()
            }, Json));
            return;
        }

        string marker = verified ? "PLAY_VERIFY_OK" : "PLAY_REP";
        stdout.WriteLine(FormattableString.Invariant(
            $"{marker} decision={decision} target={target?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} outcome={outcome} ticks={tape.Ticks.Length} sha256={tape.Ticks[^1].Hash}"));
    }

    private sealed record PlayTape(string Format, int Version, string Build, string Environment,
        PlayOptions Options, string InitialHash, PlayTapeTick[] Ticks);

    private sealed record PlayTapeTick(CommandEnvelope[] Applied, SimulationEvent[] Events, string Hash);
}

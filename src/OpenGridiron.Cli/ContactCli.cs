// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

internal static class ContactCli
{
    private const string TapeFormat = "opengridiron.contact-replay";
    private const int TapeVersion = 1;
    private const int MaximumTicks = 1500;
    private static readonly JsonSerializerOptions Json = new(CliJson.InputOptions) { IncludeFields = true };

    public static int Demo(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        CliArguments args = CliArguments.Parse(arguments,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--drill", "--seed", "--defenders", "--blockers", "--angle", "--carrier-speed", "--output"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--json" });
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("contact accepts options only.");
        }

        var options = new ContactOptions(ReadDrill(args, "--drill"), args.ULong("--seed", 42),
            args.Int("--defenders", 1, 1, 21), args.Int("--blockers", 0, 0, 3),
            Carrier: null, Defender: null, Blocker: null,
            args.Int("--angle", 0, -90, 90), args.Int("--carrier-speed", 100, 0, 100) / 100f);
        using MatchRunner match = CreateContactRunner(options);
        string initial = match.ComputeStateHash();
        var ticks = new List<ContactTapeTick>();
        for (int tick = 1; tick <= MaximumTicks; tick++)
        {
            StepResult step = match.AdvanceOneTick();
            ticks.Add(new ContactTapeTick(step.AppliedCommands.ToArray(), step.Events.ToArray(), match.ComputeStateHash()));
            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        var tape = new ContactTape(TapeFormat, TapeVersion, CliIdentity.DefaultBuildId, CliIdentity.DefaultEnvironmentId,
            options, initial, ticks.ToArray());
        if (args.Optional("--output") is { } path)
        {
            BoundedFile.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(tape, Json));
        }

        Print(stdout, match.Snapshot.Contact!.Diagnostics!.Value, tape, args.Has("--json"), verified: false);
        return tape.Ticks[^1] is { } last && LastTickEnded(tape)
            ? CliExitCodes.Success
            : CliExitCodes.VerificationFailed;
    }

    public static int Verify(IReadOnlyList<string> arguments, TextWriter stdout, TextWriter stderr)
    {
        CliArguments args = CliArguments.Parse(arguments, new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal) { "--json" });
        byte[] bytes = BoundedFile.Read(args.SinglePositional("contact-verify"), 6 * 1024 * 1024, "contact replay");
        ContactTape tape;
        try
        {
            tape = JsonSerializer.Deserialize<ContactTape>(bytes, Json) ??
                throw new CliMalformedInputException("Contact replay is empty.");
        }
        catch (JsonException error)
        {
            throw new CliMalformedInputException($"Invalid contact replay: {error.Message}", error);
        }

        if (tape.Format != TapeFormat || tape.Version != TapeVersion ||
            tape.Build != CliIdentity.DefaultBuildId || tape.Environment != CliIdentity.DefaultEnvironmentId)
        {
            throw new CliIncompatibleException("Contact replay format, version, build or environment is incompatible.");
        }

        if (tape.Options is null || !IsHash(tape.InitialHash) || tape.Ticks is not { Length: > 0 and <= MaximumTicks })
        {
            throw new CliMalformedInputException("Invalid contact replay header or tick count.");
        }

        // A verified contact tape must prove one complete repetition: exactly one PracticeRepEnded event,
        // on the final tick, with no post-whistle ticks recorded.
        int endedEvents = 0;
        int endedTick = -1;
        for (int i = 0; i < tape.Ticks.Length; i++)
        {
            if (tape.Ticks[i] is { Events: { } events })
            {
                int count = events.Count(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
                if (count > 0)
                {
                    endedEvents += count;
                    endedTick = i;
                }
            }
        }

        if (endedEvents != 1 || endedTick != tape.Ticks.Length - 1)
        {
            stderr.WriteLine("Contact replay is not a complete repetition: expected exactly one terminal rep end on the final tick.");
            return CliExitCodes.VerificationFailed;
        }

        try
        {
            using MatchRunner runner = ContactDrill.Create(tape.Options);
            if (runner.ComputeStateHash() != tape.InitialHash)
            {
                stderr.WriteLine("Contact replay diverged at initialization.");
                return CliExitCodes.VerificationFailed;
            }

            for (int i = 0; i < tape.Ticks.Length; i++)
            {
                ContactTapeTick tick = tape.Ticks[i];
                if (tick is null || tick.Applied is not { Length: <= 22 } ||
                    tick.Events is not { Length: <= 64 } || !IsHash(tick.Hash))
                {
                    throw new CliMalformedInputException($"Invalid contact replay tick {i + 1}.");
                }

                StepResult result = runner.AdvanceReplayTick(tick.Applied);
                if (!result.Events.SequenceEqual(tick.Events) || runner.ComputeStateHash() != tick.Hash)
                {
                    stderr.WriteLine($"Contact replay diverged at tick {i + 1}.");
                    return CliExitCodes.VerificationFailed;
                }
            }

            Print(stdout, runner.Snapshot.Contact!.Diagnostics!.Value, tape, args.Has("--json"), verified: true);
            return CliExitCodes.Success;
        }
        catch (ArgumentException error)
        {
            throw new CliMalformedInputException($"Invalid contact scenario or intent: {error.Message}", error);
        }
    }

    private static bool LastTickEnded(ContactTape tape) => tape.Ticks[^1].Events.Any(static fact =>
        fact.Kind == SimulationEventKind.PracticeRepEnded);

    private static MatchRunner CreateContactRunner(ContactOptions options)
    {
        try
        {
            return ContactDrill.Create(options);
        }
        catch (ArgumentException error)
        {
            // Drill-specific bounds are usage errors, not internal failures.
            throw new CliUsageException($"Invalid contact drill options: {error.Message}");
        }
    }

    private static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);

    private static ContactDrillKind ReadDrill(CliArguments args, string name) => args.Optional(name) switch
    {
        null => ContactDrillKind.OpenFieldTackle,
        "open-field" => ContactDrillKind.OpenFieldTackle,
        "line-battle" => ContactDrillKind.LineBattle,
        "contested" => ContactDrillKind.ContestedPassing,
        "carrier-contact" => ContactDrillKind.CarrierContact,
        _ => throw new CliUsageException(
            $"Unknown {name} value '{args.Optional(name)}'. Use open-field, line-battle, contested or carrier-contact.")
    };

    private static void Print(TextWriter stdout, ContactDiagnostics details, ContactTape tape, bool json, bool verified)
    {
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                verified,
                ticks = tape.Ticks.Length,
                finalHash = tape.Ticks[^1].Hash,
                repState = details.RepState.ToString(),
                tackleOutcome = details.LastTackleOutcome.ToString(),
                tackleReason = details.LastTackleReason.ToString(),
                details.LastClosingSpeedMetersPerSecond,
                fumbleReason = details.LastFumbleReason.ToString(),
                recoverer = details.LastRecoverer?.Value,
                contestOutcome = details.LastContestOutcome.ToString()
            }, Json));
            return;
        }

        string marker = verified ? "CONTACT_VERIFY_OK" : "CONTACT_REP";
        stdout.WriteLine(FormattableString.Invariant(
            $"{marker} rep={details.RepState} tackle={details.LastTackleOutcome}/{details.LastTackleReason} closing_mps={details.LastClosingSpeedMetersPerSecond:F2} fumble={details.LastFumbleReason} contest={details.LastContestOutcome} ticks={tape.Ticks.Length} sha256={tape.Ticks[^1].Hash}"));
    }

    private sealed record ContactTape(string Format, int Version, string Build, string Environment,
        ContactOptions Options, string InitialHash, ContactTapeTick[] Ticks);

    private sealed record ContactTapeTick(CommandEnvelope[] Applied, SimulationEvent[] Events, string Hash);
}

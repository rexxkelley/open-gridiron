// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Cli;

internal sealed record GoldenCase(string Id, string Offense, string Defense, ulong Seed,
    double LosXMeters, int AttackSign, string Notes, double? BallSpotYMeters = null,
    DefensiveStrengthCall? StrengthCall = null, GoldenOutcomeKind? TargetOutcome = null);

internal sealed record GoldenCorpus(int SchemaVersion, GoldenCase[] Cases)
{
    internal const int CurrentVersion = 6;

    private static readonly JsonSerializerOptions Input = new(CliJson.InputOptions)
    {
        Converters = { new JsonStringEnumConverter<DefensiveStrengthCall>(allowIntegerValues: false),
            new JsonStringEnumConverter<GoldenOutcomeKind>(allowIntegerValues: false) }
    };

    internal static byte[] Encode(GoldenCorpus corpus) => JsonSerializer.SerializeToUtf8Bytes(corpus, Input);

    internal static string EncodeCase(GoldenCase entry) => JsonSerializer.Serialize(entry, Input);

    internal static GoldenCorpus Read(byte[] bytes)
    {
        GoldenCorpus? corpus;
        try
        {
            corpus = JsonSerializer.Deserialize<GoldenCorpus>(bytes, Input);
        }
        catch (JsonException error)
        {
            throw new CliMalformedInputException($"Invalid golden corpus: {error.Message}", error);
        }

        if (corpus is not { SchemaVersion: >= 1 and <= CurrentVersion, Cases.Length: > 0 and <= 256 })
        {
            throw new CliMalformedInputException("Golden corpus v1 through v6 must have 1 to 256 cases.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (GoldenCase entry in corpus.Cases)
        {
            if (entry is null || !IsSlug(entry.Id) || !IsSlug(entry.Offense) || !IsSlug(entry.Defense) ||
                entry.Notes is not { Length: > 0 and <= 512 } || entry.AttackSign is not (1 or -1) ||
                !double.IsFinite(entry.LosXMeters) ||
                Math.Abs(entry.LosXMeters) >= FieldDimensions.Reference.GoalLineXMeters ||
                MathF.Abs((float)entry.LosXMeters) >= (float)FieldDimensions.Reference.GoalLineXMeters ||
                (entry.BallSpotYMeters is { } y &&
                    (!double.IsFinite(y) || Math.Abs(y) >= FieldDimensions.Reference.SidelineYMeters)))
            {
                throw new CliMalformedInputException($"Invalid golden case '{entry?.Id}'.");
            }

            if (!ids.Add(entry.Id))
            {
                throw new CliMalformedInputException($"Duplicate golden case '{entry.Id}'.");
            }
        }

        return corpus;
    }

    internal GoldenPlay[] Resolve(string playsRoot)
    {
        var definitions = new Dictionary<string, PlayDefinition>(StringComparer.Ordinal);
        return Array.ConvertAll(Cases, entry => new GoldenPlay(entry, new PlayOptions(
            Load(entry.Offense, offense: true), Load(entry.Defense, offense: false),
            Seed: entry.Seed, LineOfScrimmageXMeters: (float)entry.LosXMeters, AttackSign: entry.AttackSign, FullField: true)
        {
            DefensiveStrengthCall = entry.StrengthCall ?? DefensiveStrengthCall.Auto
        }));

        PlayDefinition Load(string id, bool offense)
        {
            string name = id + (offense ? ".offense.json" : ".defense.json");
            if (!definitions.TryGetValue(name, out PlayDefinition? definition))
            {
                string path = Path.Combine(playsRoot, name);
                try
                {
                    definition = offense ? PlaybookLoader.LoadOffenseFile(path) : PlaybookLoader.LoadFile(path);
                }
                catch (Exception error) when (error is IOException or InvalidDataException)
                {
                    throw new CliMalformedInputException($"Could not load golden play '{name}': {error.Message}", error);
                }

                if (definition.Id != id || definition.Slots.Count != 11)
                {
                    throw new CliMalformedInputException($"Golden play '{name}' must match its ID and have eleven slots.");
                }

                definitions.Add(name, definition);
            }

            return definition;
        }
    }

    private static bool IsSlug(string? value) => value is { Length: > 0 and <= 100 } &&
        char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}

internal sealed record GoldenPlay(GoldenCase Case, PlayOptions Options);

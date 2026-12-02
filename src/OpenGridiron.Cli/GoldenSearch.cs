// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;

namespace OpenGridiron.Cli;

internal static class GoldenSearch
{
    internal const int DefaultMaximumSeeds = 2_000;

    internal static int Run(CliArguments args, string playsRoot, TextWriter stdout)
    {
        if (args.Positionals is not [string offense, string defense, string outcome] ||
            !Names.TryGetValue(outcome, out GoldenOutcomeKind requested))
        {
            throw new CliUsageException("Use golden --search <play> <coverage> <outcome> [--max-seeds N]. " +
                "Outcomes: " + string.Join(", ", Names.Keys) + ".");
        }

        string losText = args.Optional("--los-x") ?? "0";
        if (!double.TryParse(losText, NumberStyles.Float, CultureInfo.InvariantCulture, out double los))
        {
            throw new CliUsageException("--los-x must be a valid number of meters.");
        }
        int sign = args.Optional("--attack-sign") switch
        {
            null or "1" => 1,
            "-1" => -1,
            _ => throw new CliUsageException("--attack-sign must be 1 or -1.")
        };
        int limit = args.Int("--max-seeds", DefaultMaximumSeeds, 1, DefaultMaximumSeeds);
        var entry = new GoldenCase("target-" + outcome, offense, defense, 0, los, sign,
            $"Targeted outcome: {outcome}.", TargetOutcome: requested);
        byte[] bytes = GoldenCorpus.Encode(new GoldenCorpus(GoldenCorpus.CurrentVersion, [entry]));
        GoldenPlay play = GoldenCorpus.Read(bytes).Resolve(playsRoot)[0];
        int timedOut = 0;
        for (int seed = 0; seed < limit; seed++)
        {
            GoldenPlay candidate = WithSeed(play, (ulong)seed);
            GoldenOutcome result;
            try
            {
                result = GoldenTrace.Inspect(candidate);
            }
            catch (GoldenTickLimitException)
            {
                timedOut++;
                continue;
            }
            if (!result.Outcomes.Contains(requested))
            {
                continue;
            }

            stdout.WriteLine($"GOLDEN SEARCH OK inspected={seed + 1} timedOut={timedOut}");
            stdout.WriteLine(GoldenCorpus.EncodeCase(candidate.Case));
            stdout.WriteLine(JsonSerializer.Serialize(result, GoldenJson.Compact));
            return CliExitCodes.Success;
        }

        stdout.WriteLine($"GOLDEN SEARCH MISS outcome={outcome} inspected={limit} timedOut={timedOut}");
        return CliExitCodes.VerificationFailed;
    }

    private static GoldenPlay WithSeed(GoldenPlay play, ulong seed) =>
        play with { Case = play.Case with { Seed = seed }, Options = play.Options with { Seed = seed } };

    private static readonly Dictionary<string, GoldenOutcomeKind> Names =
        Enum.GetValues<GoldenOutcomeKind>().ToDictionary(
            kind => JsonNamingPolicy.KebabCaseLower.ConvertName(kind.ToString()), StringComparer.Ordinal);
}

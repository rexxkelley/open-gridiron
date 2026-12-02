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
        byte[] bytes = GoldenCorpus.Encode(new GoldenCorpus(3, [entry]));
        GoldenPlay play = GoldenCorpus.Read(bytes).Resolve(playsRoot)[0];
        var counts = new GoldenRejections();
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
                counts.RecordTimeout();
                continue;
            }
            bool hit = result.Outcomes.Contains(requested);
            if (counts.Reject(result, hit) || !hit)
            {
                continue;
            }

            stdout.WriteLine($"GOLDEN SEARCH OK inspected={seed + 1} {counts}");
            stdout.WriteLine(GoldenCorpus.EncodeCase(candidate.Case));
            stdout.WriteLine(JsonSerializer.Serialize(result, GoldenJson.Compact));
            return CliExitCodes.Success;
        }

        stdout.WriteLine($"GOLDEN SEARCH MISS outcome={outcome} inspected={limit} {counts}");
        return CliExitCodes.VerificationFailed;
    }

    internal static GoldenPlay WithSeed(GoldenPlay play, ulong seed) =>
        play with { Case = play.Case with { Seed = seed }, Options = play.Options with { Seed = seed } };

    private static readonly Dictionary<string, GoldenOutcomeKind> Names =
        Enum.GetValues<GoldenOutcomeKind>().ToDictionary(
            kind => JsonNamingPolicy.KebabCaseLower.ConvertName(kind.ToString()), StringComparer.Ordinal);
}

internal sealed class GoldenRejections
{
    private readonly SortedDictionary<string, int> _sites = new(StringComparer.Ordinal);

    private GoldenMinimumMargin? _first;

    internal int Count { get; private set; }
    internal int OutcomeMatches { get; private set; }
    internal int TimedOut { get; private set; }
    internal IReadOnlyDictionary<string, int> Sites => _sites;

    internal void RecordTimeout() => TimedOut++;

    internal bool Reject(GoldenOutcome outcome, bool matchesOutcome)
    {
        if (outcome.MinimumMargin is not { Relative: < GoldenMargins.RequiredMinimum } minimum)
        {
            return false;
        }

        _first ??= minimum;
        Count++;
        if (matchesOutcome)
        {
            OutcomeMatches++;
        }
        foreach (GoldenMinimumMargin margin in outcome.MarginsBySite)
        {
            if (GoldenMargins.IsRejectionSite(margin.Site) &&
                margin.Relative < GoldenMargins.RequiredMinimum)
            {
                string site = margin.Site.ToString();
                _sites[site] = _sites.GetValueOrDefault(site) + 1;
            }
        }
        return true;
    }

    public override string ToString() =>
        $"rejected={Count} timedOut={TimedOut} rejectedOutcomeMatches={OutcomeMatches} " +
        $"sites=[{string.Join(", ", _sites.Select(site => $"{site.Key}:{site.Value}"))}]" +
        (_first is null ? "" : FormattableString.Invariant(
            $" first=[{_first.Site} tick={_first.Tick} value={_first.Value:R} threshold={_first.Threshold:R}]"));
}

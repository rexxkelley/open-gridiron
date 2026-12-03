// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

internal static class CoverageLoader
{
    private const int MaximumBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        AllowOutOfOrderMetadataProperties = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal static CoverageDocument Load(ReadOnlySpan<byte> json)
    {
        Require(json.Length <= MaximumBytes, "DocumentTooLarge");
        CoverageDocument document = JsonSerializer.Deserialize<CoverageDocument>(json, Options)
            ?? throw new InvalidDataException("Coverage document is null.");
        Validate(document);
        return document;
    }

    internal static void Validate(CoverageDocument document)
    {
        Require(document.SchemaVersion == 2, "UnsupportedVersion");
        Require(!string.IsNullOrWhiteSpace(document.Name) && Encoding.UTF8.GetByteCount(document.Name) <= 80 &&
            document.Id.Length is > 0 and <= 80 && document.Id[0] != '-' && document.Id[^1] != '-' &&
            document.Id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'), "InvalidIdentity");

        CoverageRuleset rules = document.Applicability.Ruleset;
        int expected = document.Applicability.Format switch
        {
            CoverageFormat.Pro11 or CoverageFormat.College11 or CoverageFormat.HighSchool11 => 11,
            CoverageFormat.EightMan => 8,
            CoverageFormat.SevenOnSeven => 7,
            CoverageFormat.FiveOnFiveFlag => 5,
            _ => 0
        };
        double numbers = document.Applicability.NumbersInsetFromSidelineMeters;
        Require(expected > 0 && rules.PlayersPerSide == expected && rules.MinPlayersOnLine <= expected &&
            rules.TickRateHz == 60 && rules.EligibleNumbering == EligibleNumbering.Standard &&
            (float)(rules.FieldLengthMeters / 2) > 0 && rules.EndZoneDepthMeters > 0 &&
            float.IsFinite((float)rules.EndLine) && (float)rules.EndLine > (float)(rules.FieldLengthMeters / 2) &&
            (float)rules.Sideline > 0 && float.IsFinite((float)rules.Sideline) &&
            rules.HashInsetFromSidelineMeters >= 0 && rules.HashInsetFromSidelineMeters <= rules.Sideline &&
            numbers > 0 && numbers < rules.Sideline, "InvalidApplicability");

        Recognition r = document.Recognition;
        Require(r.ShortDepthMeters > 0 && r.ShortDepthMeters < r.VerticalDepthMeters &&
            r.VerticalDepthMeters <= rules.FieldLengthMeters && r.DirectionMinMetersPerSecond is > 0 and <= 20 &&
            r.ConfirmTicks >= 1 && r.ConfirmTicks <= r.EarlyReadTicks &&
            r.EarlyReadTicks <= 120 && r.BreakReactionTicks <= 120, "InvalidRecognition");
        Require(!document.Checks.IsDefaultOrEmpty, "MissingChecks");
        var distributions = new HashSet<Distribution>();
        for (int i = 0; i < document.Checks.Length; i++)
        {
            CoverageCheck check = document.Checks[i] ?? throw new InvalidDataException($"Null check at {i}.");
            Require(distributions.Add(check.Distribution), "DuplicateCheck", i);
            ValidateCheck(check, rules, i);
        }
    }

    private static void ValidateCheck(CoverageCheck check, CoverageRuleset rules, int index)
    {
        Distribution d = check.Distribution;
        int size = rules.PlayersPerSide;
        Require(d.Count > 0 && d.Count < size, "InvalidDistribution", index);
        Require(!check.Assignments.IsDefault && check.Assignments.Length == size, "InvalidDefenderSlots", index);
        for (int slot = 0; slot < size; slot++)
        {
            Require(check.Assignments[slot]?.Slot == slot, "InvalidDefenderSlots", index, slot);
        }

        int primaries = 0;
        var rushes = new List<RushLane>();
        for (int slot = 0; slot < size; slot++)
        {
            Job job = check.Assignments[slot].Job;
            if (job is ManJob man)
            {
                Require(man.CushionMeters >= 0 && man.CushionMeters <= rules.FieldLengthMeters,
                    "InvalidLandmark", index, slot);
                Require(man.GreenDog is null || man.Target is BackfieldReceiver, "InvalidRush", index, slot);
                ValidateHelp(check, man.Leverage, index, slot);
            }
            if (job is ZoneJob zone)
            {
                ValidateDrop(zone.Landmark, zone.HalfWidthMeters, rules, index, slot);
                Require(zone.DeepLane is null || zone.Landmark.DepthMeters > 0, "InvalidLandmark", index, slot);
                ReadOnlySpan<MatchRule> matches = zone.Rules.AsSpan();
                for (int j = 0; j < matches.Length; j++)
                {
                    MatchRule rule = matches[j] ?? throw new InvalidDataException($"Null match rule in check {index}, slot {slot}.");
                    Require(d.Index(rule.When.Receiver) >= 0 && d.Index(rule.Action.Receiver) >= 0 &&
                        (rule.And is not { } and || d.Index(and.Receiver) >= 0), "InvalidReceiver", index, slot);
                    Require(rule.And is not { } both || !Implies(rule.When, both) && !Implies(both, rule.When),
                        "InvalidRule", index, slot);
                    Require(rule.Action is not Cap || zone.DeepLane.HasValue, "InvalidRule", index, slot);
                    foreach (MatchRule earlier in matches[..j])
                    {
                        Require(!Covers(rule, earlier.When) ||
                            earlier.And is { } second && !Covers(rule, second), "InvalidRule", index, slot);
                    }
                    if (rule.Action is Carry c) ValidateHelp(check, c.Leverage, index, slot);
                    if (rule.Action is Cap cap) ValidateHelp(check, cap.Leverage, index, slot);
                    if (rule.Action is Support s) ValidateHelp(check, s.Leverage, index, slot);
                }
            }
            if (job is SpyJob spy) ValidateDrop(spy.Landmark, spy.HalfWidthMeters, rules, index, slot);
            foreach (ReceiverKey key in PrimaryReads(job))
            {
                int receiver = d.Index(key);
                Require(receiver >= 0, "InvalidReceiver", index, slot);
                Require((primaries & (1 << receiver)) == 0, "DuplicatePrimaryRead", index, slot);
                primaries |= 1 << receiver;
            }

            RushLane? rush = job as RushLane ?? (job as ManJob)?.GreenDog;
            if (rush is not null)
            {
                Require(!rush.Path.IsDefault && rush.Path.Length is >= 1 and <= 4 &&
                    rush.Path[^1].DepthMeters <= 0 && !(rush.Contain && rush.Gap is RushGap.A or RushGap.B) &&
                    rush.Path.All(p => ValidLandmark(p, rules)), "InvalidRush", index, slot);
                Require(!rushes.Any(p => p.Side == rush.Side &&
                    (p.Gap == rush.Gap || p.Contain && rush.Contain)), "DuplicateRushLane", index, slot);
                rushes.Add(rush);
            }
        }
        Require(primaries == (1 << d.Count) - 1, "MissingPrimaryRead", index);
        ValidateDeep(check, index);
        ValidateExchanges(check, index);
    }

    private static void ValidateDeep(CoverageCheck check, int index)
    {
        var shared = new HashSet<(int, int)>();
        foreach (SharedDeep share in check.SharedDeep.AsSpan())
        {
            Require(share is not null, "InvalidDeepShare", index);
            int first = share!.FirstSlot;
            int second = share.SecondSlot;
            Require(first < second && !string.IsNullOrWhiteSpace(share.Reason) &&
                Encoding.UTF8.GetByteCount(share.Reason) <= 80 &&
                Lane(first) is { } a && Lane(second) is { } b && Overlaps(a, b) &&
                shared.Add((first, second)), "InvalidDeepShare", index, first);
        }
        for (int first = 0; first < check.Assignments.Length; first++)
        {
            if (Lane(first) is not { } a) continue;
            for (int second = first + 1; second < check.Assignments.Length; second++)
            {
                Require(Lane(second) is not { } b || !Overlaps(a, b) || shared.Contains((first, second)),
                    "DeepOverlap", index, second);
            }
        }

        DeepLane? Lane(int slot) => (JobAt(check, slot) as ZoneJob)?.DeepLane;
    }

    private static void ValidateExchanges(CoverageCheck check, int index)
    {
        Distribution d = check.Distribution;
        var seen = new HashSet<CoverageExchange>();
        foreach (CoverageExchange exchange in check.Exchanges.AsSpan())
        {
            bool valid = exchange switch
            {
                HandOff h => h.FromSlot != h.ToSlot && d.Index(h.When.Receiver) >= 0 &&
                    CanOwn(JobAt(check, h.FromSlot), h.When.Receiver) && JobAt(check, h.ToSlot) is ZoneJob,
                Swap s => s.FirstSlot < s.SecondSlot && s.FirstReceiver != s.SecondReceiver &&
                    (s.When.Receiver == s.FirstReceiver || s.When.Receiver == s.SecondReceiver) &&
                    d.Index(s.FirstReceiver) >= 0 && d.Index(s.SecondReceiver) >= 0 &&
                    CanOwn(JobAt(check, s.FirstSlot), s.FirstReceiver) &&
                    CanOwn(JobAt(check, s.SecondSlot), s.SecondReceiver),
                BunchRotate r => r.OutsideSlot != r.PointSlot && r.PointSlot != r.InsideSlot && r.OutsideSlot != r.InsideSlot &&
                    r is { OutsideReceiver: NumberedReceiver o, PointReceiver: NumberedReceiver p, InsideReceiver: NumberedReceiver i } &&
                    o.Side == p.Side && p.Side == i.Side && o != p && p != i && o != i &&
                    d.Index(o) >= 0 && d.Index(p) >= 0 && d.Index(i) >= 0 &&
                    CanOwn(JobAt(check, r.OutsideSlot), o) && CanOwn(JobAt(check, r.PointSlot), p) &&
                    CanOwn(JobAt(check, r.InsideSlot), i),
                _ => false
            };
            Require(valid && seen.Add(exchange!), "InvalidExchange", index);
        }

        var stunting = new HashSet<byte>();
        foreach (Stunt stunt in check.Stunts.AsSpan())
        {
            Require(stunt is not null && JobAt(check, stunt.PenetratorSlot) is RushLane penetrator &&
                JobAt(check, stunt.LooperSlot) is RushLane looper && penetrator.Side == looper.Side &&
                looper.Path.Length >= 2 && stunt.DelayTicks is >= 1 and <= 60 &&
                stunting.Add(stunt.PenetratorSlot) && stunting.Add(stunt.LooperSlot), "InvalidStunt", index);
        }

        var blitzers = new HashSet<byte>();
        var droppers = new HashSet<byte>();
        foreach (PressureReplacement r in check.PressureReplacements.AsSpan())
        {
            Require(r is not null && JobAt(check, r.BlitzerSlot) is RushLane &&
                JobAt(check, r.DropperSlot) is ZoneJob { Eyes: ZoneEyes.Hot, DeepLane: null } zone &&
                zone.Reads.Contains(r.HotRead) && d.Index(r.HotRead) >= 0 &&
                blitzers.Add(r.BlitzerSlot) && droppers.Add(r.DropperSlot), "InvalidPressureReplacement", index);
        }
    }

    private static bool CanOwn(Job? job, ReceiverKey key) => job switch
    {
        ManJob man => man.Target == key,
        ZoneJob zone => !zone.Rules.IsDefault && zone.Rules.Any(r => r.Action is Carry c && c.Receiver == key),
        _ => false
    };

    private static Job? JobAt(CoverageCheck c, int slot) => slot < c.Assignments.Length ? c.Assignments[slot].Job : null;

    private static ImmutableArray<ReceiverKey> PrimaryReads(Job job) => job switch
    {
        ManJob man => [man.Target],
        ZoneJob zone when !zone.Reads.IsDefault => zone.Reads,
        _ => []
    };

    private static void ValidateHelp(CoverageCheck check, Leverage leverage, int index, int slot) =>
        Require(leverage.HelpSlot is not { } helper || helper != slot && JobAt(check, helper) is ZoneJob,
            "InvalidHelp", index, slot);

    private static void ValidateDrop(Landmark p, double width, CoverageRuleset rules, int index, int slot) =>
        Require(ValidLandmark(p, rules) && p.DepthMeters >= 0 && width > 0 && width <= rules.WidthMeters,
            "InvalidLandmark", index, slot);

    private static bool ValidLandmark(Landmark p, CoverageRuleset rules) =>
        Math.Abs(p.DepthMeters) <= rules.FieldLengthMeters + rules.EndZoneDepthMeters &&
        Math.Abs(p.OffsetOutwardMeters) <= rules.WidthMeters;

    private static bool Covers(MatchRule r, RouteRead read) =>
        Implies(r.When, read) || r.And is { } and && Implies(and, read);

    private static bool Implies(RouteRead given, RouteRead required) =>
        given.Receiver == required.Receiver && (given.Cue == required.Cue ||
            (given.Cue, required.Cue) is (RouteCue.EarlyFlat, RouteCue.Flat) or (RouteCue.Vertical, RouteCue.VerticalStem));

    internal static (int Low, int High) LaneBounds(DeepLane lane) => lane switch
    {
        DeepLane.AwayHalf => (0, 6), DeepLane.CallHalf => (6, 12),
        DeepLane.AwayThird => (0, 4), DeepLane.MiddleThird => (4, 8), DeepLane.CallThird => (8, 12),
        DeepLane.AwayOuterQuarter => (0, 3), DeepLane.AwayInnerQuarter => (3, 6),
        DeepLane.CallInnerQuarter => (6, 9), DeepLane.CallOuterQuarter => (9, 12),
        _ => throw new ArgumentOutOfRangeException(nameof(lane))
    };

    private static bool Overlaps(DeepLane a, DeepLane b)
    {
        var (loA, hiA) = LaneBounds(a);
        var (loB, hiB) = LaneBounds(b);
        return loA < hiB && loB < hiA;
    }

    private static void Require(bool condition, string code, int? check = null, int? slot = null)
    {
        if (!condition) throw new InvalidDataException($"Coverage {code} (check {check}, slot {slot}).");
    }
}

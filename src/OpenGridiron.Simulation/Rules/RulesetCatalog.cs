// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Rules;

/// <summary>Loads bounded data-only ruleset documents. The built-in definition is pinned to the 2025 edition.</summary>
public static class RulesetCatalog
{
    public static RulesetDefinition Pro2025 { get; } = new();
    public static RulesetDefinition CollegeScrimmage { get; } = new(
        Id: "college-scrimmage-v1", Name: "College scrimmage", ReferenceRulebookEdition: "2025 NCAA scrimmage")
    {
        FieldFormat = ScrimmageFieldFormat.College,
        IneligibleDownfieldLimitYards = 3f,
        DefensiveContactLimitYards = 0f,
        DefensiveHoldingPenaltyYards = 10,
        IneligibleDownfieldRequiresCrossingLineOfScrimmage = true,
        IneligibleDownfieldAllowsContinuousBlock = false,
        IneligibleDownfieldAllowsStopAfterSeparation = false,
        IneligibleDownfieldExemptsSidelineThrowaway = true
    };
    public static RulesetDefinition HighSchoolScrimmage { get; } = new(
        Id: "high-school-scrimmage-v1", Name: "High school scrimmage", ReferenceRulebookEdition: "2025 NFHS scrimmage")
    {
        FieldFormat = ScrimmageFieldFormat.HighSchool,
        IneligibleDownfieldLimitYards = 2f,
        DefensiveContactLimitYards = 0f,
        DefensiveHoldingPenaltyYards = 10,
        IneligibleDownfieldRequiresCrossingLineOfScrimmage = true,
        IneligibleDownfieldAllowsContinuousBlock = false,
        IneligibleDownfieldAllowsStopAfterSeparation = false
    };
    public const int MaximumDocumentBytes = 16 * 1024;

    public static RulesetDefinition ForScrimmage(ScrimmageFieldFormat format) => format switch
    {
        ScrimmageFieldFormat.Professional => Pro2025,
        ScrimmageFieldFormat.College => CollegeScrimmage,
        ScrimmageFieldFormat.HighSchool => HighSchoolScrimmage,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 8
    };

    public static RulesetDefinition Load(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IsEmpty || utf8Json.Length > MaximumDocumentBytes)
        {
            throw new InvalidDataException("Ruleset document exceeds the allowed size or is empty.");
        }

        try
        {
            RulesetDefinition ruleset = JsonSerializer.Deserialize<RulesetDefinition>(utf8Json, Options)
                ?? throw new InvalidDataException("A ruleset object is required.");
            Validate(ruleset);
            return ruleset;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Invalid ruleset document.", exception);
        }
    }

    public static byte[] Save(RulesetDefinition ruleset)
    {
        Validate(ruleset);
        return JsonSerializer.SerializeToUtf8Bytes(ruleset, Options);
    }

    internal static void Validate(RulesetDefinition ruleset)
    {
        ArgumentNullException.ThrowIfNull(ruleset);
        ruleset.Validate();
        if (StringComparer.Ordinal.Equals(ruleset.Id, Pro2025.Id) && ruleset != Pro2025)
        {
            throw new ArgumentException("A modified ruleset requires its own ID.", nameof(ruleset));
        }
    }
}

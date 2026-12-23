// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>Constructs one 11v11 assignment-driven play repetition for the client and headless drivers.</summary>
public static class PlayDrill
{
    public const string BackendId = "m4-play-v7";
    public static PlayerId QuarterbackId { get; } = new(1);
    public static ControllerId Controller { get; } = new(1);

    /// <summary>Last play tick on which a designed exchange can be executed by authority.</summary>
    public static int ExchangeEndTick(PlayDefinition offense) => OffenseCoordination.ExchangeEnd(offense);

    /// <summary>Roster identity of the designed handoff recipient, if the call has one.</summary>
    public static PlayerId? HandoffTarget(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        int slot = OffenseCoordination.HandoffSlot(offense);
        return slot > 0 ? new PlayerId(slot + 1) : null;
    }

    private static readonly JsonSerializerOptions DigestJsonOptions = new() { IncludeFields = true };

    public static MatchRunner Create(PlayOptions options) => Create(options, new MatchId(41));

    internal static MatchRunner Create(PlayOptions options, MatchId playId)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        OffenseCoordination.ValidateHandoffRecipient(options.Offense);
        if (!Enum.IsDefined(options.DefensiveStrengthCall))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Undefined defensive strength call.");
        }

        PlayOptions frozen = Freeze(options);
        var configuration = new SimulationConfiguration(1, 60, FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters);
        var metadata = new ReplayMetadata(ContractVersion.Current, playId, configuration,
            ContentDigest(frozen), MatchRunner.RulesId, BackendId, "m4-play-practice",
            "m4-practice-local", MatchRunner.RandomAlgorithmId,
            new DeterministicSeeds(frozen.Seed, frozen.Seed ^ 0xA8539FUL, frozen.Seed ^ 0x1AEC2BUL));
        PlayerInitialization[] roster = BuildRoster(frozen);
        return new MatchRunner(metadata, roster, frozen);
    }

    /// <summary>
    /// Copies and canonicalizes caller-supplied play definitions and ability overrides into immutable arrays
    /// sorted by slot so post-create mutations or slot reordering cannot alter live simulation state or hashes.
    /// </summary>
    internal static PlayOptions Freeze(PlayOptions options)
    {
        PlayDefinition offense = Canonicalize(OffenseForField(options));
        PlayDefinition defense = Canonicalize(options.Defense);
        IReadOnlyList<SlotAbilityOverride>? overrides = options.AbilityOverrides is { Count: > 0 } list
            ? [.. list.OrderBy(static entry => entry.Slot)]
            : null;
        return options with
        {
            Offense = offense,
            Defense = defense,
            AbilityOverrides = overrides
        };
    }

    private static PlayDefinition Canonicalize(PlayDefinition definition) => definition with
    {
        Slots = [.. definition.Slots.OrderBy(static slot => slot.Slot)],
        Assignments = [.. definition.Assignments.OrderBy(static assignment => assignment.Slot)]
    };

    /// <summary>
    /// The play executes from its committed pre-snap alignment: authored motion is applied before the full-field
    /// eligibility pass, so a motioned receiver is aligned, covered and targeted from its motion spot.
    /// </summary>
    internal static PlayDefinition OffenseForField(PlayOptions options)
    {
        PlayDefinition offense = PreSnapMotion.CommitAuthoredMotion(options.Offense);
        return !options.UsesFullField ? offense : offense with
        {
            Slots = [.. offense.Slots.Select(slot => slot with
            {
                Eligible = AlignmentValidator.IsEligibleReceiver(offense, slot)
            })]
        };
    }

    /// <summary>
    /// Deterministic content identity for the joined play pair, effective coverage shell, and optional ability
    /// overrides. Excludes <see cref="PlayOptions.IncludeDecisionDiagnostics"/> so diagnostic tracing never alters
    /// replay identity or simulation hashes.
    /// </summary>
    public static string ContentDigest(PlayOptions options)
    {
        string offense = PlaybookLoader.ComputeDigest(OffenseForField(options));
        string defense = PlaybookLoader.ComputeDigest(options.Defense);
        CoverageShell effectiveShell = options.Defense.Shell ?? options.Shell;
        string overrides = options.AbilityOverrides is { Count: > 0 }
            ? JsonSerializer.Serialize(
                options.AbilityOverrides.OrderBy(static entry => entry.Slot).ToArray(),
                DigestJsonOptions)
            : string.Empty;
        string field = options.UsesFullField
            ? string.Create(CultureInfo.InvariantCulture,
                $"|scrimmage-v1|{options.LineOfScrimmageXMeters:R}|{options.AttackSign}|{ScrimmageCalibration.ProfileId}")
            : string.Empty;
        string ballSpot = options.BallSpotYMeters == 0f
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"|ball-spot-v1|{options.BallSpotYMeters:R}");
        string fieldFormat = options.FieldFormat == ScrimmageFieldFormat.Professional
            ? string.Empty
            : $"|field-format-v1|{options.FieldFormat}";
        string strength = options.DefensiveStrengthCall == DefensiveStrengthCall.Auto
            ? string.Empty
            : $"|strength-call-v1|{options.DefensiveStrengthCall}";
        string slide = options.ProtectionSlide == ProtectionSlide.None
            ? string.Empty
            : $"|protection-slide-v1|{options.ProtectionSlide}";
        string reposition = options.DefenderAlignmentOverride is { } alignment
            ? string.Create(CultureInfo.InvariantCulture,
                $"|defender-align-v1|{alignment.PlayerId}|{alignment.AlignmentMeters.X:R}|{alignment.AlignmentMeters.Y:R}")
            : string.Empty;
        string skilled = options.SkilledMovement ? "|skilled-movement-v1" : string.Empty;
        string snap = options.Snap is { } called ? $"|snap-v1|{called}" : string.Empty;
        string coverage = CoveragePlaybook.Resolve(options.Defense.Id) is { } install
            ? "|coverage-v2-live-1|" + install.Digest
            : string.Empty;
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Concat(offense, defense, effectiveShell.ToString(), overrides, field, ballSpot, fieldFormat,
                strength, slide, reposition, skilled, snap, coverage)));
        return Convert.ToHexStringLower(bytes);
    }

    private static PlayerInitialization[] BuildRoster(PlayOptions options)
    {
        RoleAbilityProfiles.ResolvedRoster resolved = RoleAbilityProfiles.Resolve(options);
        int offenseCount = options.Offense.Slots.Count;
        var frame = ScrimmageFrame.For(options);
        var roster = new PlayerInitialization[resolved.Slots.Length];
        for (int slot = 0; slot < roster.Length; slot++)
        {
            bool offense = slot < offenseCount;
            int local = offense ? slot : slot - offenseCount;
            PlaySlot source = resolved.Slots[slot];
            Vector3 position = new(source.AlignmentMeters.X, source.AlignmentMeters.Y, 0);
            double heading = offense ? 0 : -Math.PI;
            if (options.UsesFullField)
            {
                position = ScrimmageFrame.ClampInsideField(frame.ToWorld(position));
                heading = frame.Heading(heading);
            }
            ControllerId? controller = offense
                ? local == 0 || !options.ScriptedQuarterback && source.Eligible ? Controller : null
                : new ControllerId(2);
            roster[slot] = new PlayerInitialization(
                new PlayerSnapshot(new EntityId(slot + 1), new PlayerId(slot + 1),
                    new TeamId(offense ? 1 : 2), position, Vector3.Zero, heading),
                resolved.Physicals[slot],
                controller);
        }

        return roster;
    }
}

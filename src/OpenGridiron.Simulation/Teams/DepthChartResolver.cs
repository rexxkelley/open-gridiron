// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Teams;

/// <summary>Why a depth-chart backup replaced the nominal starter at a play slot.</summary>
public enum DepthChartSubstitutionReason
{
    FatigueRotation,
    CumulativeWear,
    InjuryUnavailable,
    MultiSlotDepth
}

/// <summary>Deterministic record of a legal depth-chart substitution at one play slot.</summary>
public sealed record DepthChartSubstitution(
    int Slot,
    PositionRole SlotRole,
    RosterPlayerDefinition Starter,
    RosterPlayerDefinition ActivePlayer,
    DepthChartSubstitutionReason Reason,
    float StarterFatigue,
    float StarterWear,
    float ActiveFatigue,
    string Summary);

/// <summary>Tuning for one depth-chart resolution.</summary>
public sealed record DepthChartOptions(float SubstitutionThreshold = 0.72f)
{
    /// <summary>Default fatigue at or above which a fresh depth-chart backup is preferred.</summary>
    public const float DefaultSubstitutionThreshold = 0.72f;

    /// <summary>Shared immutable default options.</summary>
    public static DepthChartOptions Default { get; } = new();

    /// <summary>Rejects a threshold outside the normalized fatigue interval.</summary>
    public void Validate()
    {
        if (!(SubstitutionThreshold is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(SubstitutionThreshold), "The substitution threshold must be between zero and one.");
        }
    }
}

/// <summary>
/// One resolved lineup side. Lineup entries follow the play's ascending slot order. Override slots are
/// zero through ten for offense and eleven through twenty-one for defense, matching
/// <see cref="PlayOptions.AbilityOverrides"/> and the canonical slot order used by the intelligence layer.
/// </summary>
public sealed record DepthChartResolution(
    TeamDefinition Team,
    PlayDefinition Play,
    bool IsOffense,
    ImmutableArray<RosterPlayerDefinition> Lineup,
    ImmutableArray<SlotAbilityOverride> AbilityOverrides,
    RosterPlayerDefinition KickerPlayer,
    KickerAttributes Kicker,
    RosterPlayerDefinition PunterPlayer,
    KickerAttributes Punter)
{
    /// <summary>First override slot for this side: zero for offense and eleven for defense.</summary>
    public int SlotOffset => IsOffense ? 0 : 11;

    /// <summary>Legal depth-chart substitutions applied when resolving this lineup.</summary>
    public ImmutableArray<DepthChartSubstitution> Substitutions { get; init; } = [];
}

/// <summary>Both sides of one scrimmage together with the combined twenty-two ability overrides.</summary>
public sealed record DepthChartMatchup(
    DepthChartResolution Offense,
    DepthChartResolution Defense,
    ImmutableArray<SlotAbilityOverride> AbilityOverrides);

/// <summary>
/// Resolves a play definition's slot roles against a team's depth chart. Starters are used in depth order;
/// when a starter's fatigue reaches the configured threshold, the next available role player is substituted.
/// Every participant receives an immutable ability override carrying team physical, contact, catch,
/// quarterback and intelligence values, scaled for active fatigue.
/// </summary>
public static class DepthChartResolver
{
    private static readonly PositionRole[] FullbackRoles =
        [PositionRole.Fullback, PositionRole.RunningBack];

    private static readonly PositionRole[] TightEndRoles =
        [PositionRole.TightEnd, PositionRole.Tackle, PositionRole.Guard];

    private static readonly PositionRole[] LinebackerRoles =
        [PositionRole.Linebacker, PositionRole.Safety, PositionRole.Cornerback];

    /// <summary>Resolves the offensive side of a play with override slots zero through ten.</summary>
    public static DepthChartResolution ResolveOffense(
        TeamDefinition team, PlayDefinition offense, FatigueTracker? fatigue = null,
        DepthChartOptions? options = null) =>
        Resolve(team, offense, isOffense: true, fatigue, options);

    /// <summary>Resolves the defensive side of a play with override slots eleven through twenty-one.</summary>
    public static DepthChartResolution ResolveDefense(
        TeamDefinition team, PlayDefinition defense, FatigueTracker? fatigue = null,
        DepthChartOptions? options = null) =>
        Resolve(team, defense, isOffense: false, fatigue, options);

    /// <summary>
    /// Resolves one side of a play. The team and play are expected to be validated already; the play is
    /// contract-validated here and the team's role coverage is checked lazily per slot.
    /// </summary>
    public static DepthChartResolution Resolve(
        TeamDefinition team,
        PlayDefinition play,
        bool isOffense,
        FatigueTracker? fatigue = null,
        DepthChartOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(play);
        play.Validate();
        options ??= DepthChartOptions.Default;
        options.Validate();

        PlaySlot[] slots = [.. play.Slots.OrderBy(slot => slot.Slot)];
        if (slots.Length > 11)
        {
            throw new InvalidDataException("Depth chart resolution requires at most eleven play slots.");
        }

        int offset = isOffense ? 0 : 11;
        var candidates = new Dictionary<PositionRole, RosterPlayerDefinition[]>();
        var occurrences = new Dictionary<PositionRole, int>();
        var used = new HashSet<PlayerId>();
        var lineup = ImmutableArray.CreateBuilder<RosterPlayerDefinition>(slots.Length);
        var overrides = ImmutableArray.CreateBuilder<SlotAbilityOverride>(slots.Length);
        var substitutions = ImmutableArray.CreateBuilder<DepthChartSubstitution>();
        for (int index = 0; index < slots.Length; index++)
        {
            PlaySlot slot = slots[index];
            RosterPlayerDefinition[] rolePlayers = CandidatesFor(team, slot.Role, candidates);
            int occurrence = occurrences.TryGetValue(slot.Role, out int seen) ? seen : 0;
            occurrences[slot.Role] = occurrence + 1;
            RosterPlayerDefinition nominal = rolePlayers[occurrence % rolePlayers.Length];
            RosterPlayerDefinition player = SelectPlayer(
                rolePlayers, occurrence, used, fatigue, options.SubstitutionThreshold, slot.Role);
            used.Add(player.PlayerId);
            lineup.Add(player);
            if (player.PlayerId != nominal.PlayerId)
            {
                substitutions.Add(CreateSubstitution(
                    offset + index, slot.Role, nominal, player, fatigue, options.SubstitutionThreshold));
            }

            PlayerPhysicalProperties physical = fatigue is null
                ? player.Physical
                : fatigue.ApplyPhysical(player.PlayerId, player.Physical);
            ContactAttributes contact = fatigue is null
                ? player.Contact
                : fatigue.ApplyContact(player.PlayerId, player.Contact);
            overrides.Add(new SlotAbilityOverride(
                offset + index,
                physical,
                contact,
                player.Catch,
                player.Quarterback,
                player.Intelligence));
        }

        RosterPlayerDefinition kickerPlayer = SelectKickerPlayer(team);
        RosterPlayerDefinition punterPlayer = SelectPunterPlayer(team);
        return new DepthChartResolution(
            team,
            play,
            isOffense,
            lineup.MoveToImmutable(),
            overrides.MoveToImmutable(),
            kickerPlayer,
            kickerPlayer.Kicker!,
            punterPlayer,
            punterPlayer.Kicker!)
        {
            Substitutions = substitutions.ToImmutable()
        };
    }

    /// <summary>Resolves both sides and concatenates their overrides into one twenty-two-slot array.</summary>
    public static DepthChartMatchup ResolveMatchup(
        TeamDefinition offenseTeam,
        PlayDefinition offense,
        TeamDefinition defenseTeam,
        PlayDefinition defense,
        FatigueTracker? fatigue = null,
        DepthChartOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(offense);
        ArgumentNullException.ThrowIfNull(defense);
        if (offense.Slots.Count != 11 || defense.Slots.Count != 11)
        {
            throw new ArgumentException(
                "Matchup resolution requires eleven slots on each side.", nameof(offense));
        }

        DepthChartResolution offenseSide = ResolveOffense(offenseTeam, offense, fatigue, options);
        DepthChartResolution defenseSide = ResolveDefense(defenseTeam, defense, fatigue, options);
        var combined = ImmutableArray.CreateBuilder<SlotAbilityOverride>(
            offenseSide.AbilityOverrides.Length + defenseSide.AbilityOverrides.Length);
        combined.AddRange(offenseSide.AbilityOverrides);
        combined.AddRange(defenseSide.AbilityOverrides);
        return new DepthChartMatchup(offenseSide, defenseSide, combined.MoveToImmutable());
    }

    /// <summary>Convenience alias for <see cref="ResolveMatchup"/>.</summary>
    public static DepthChartMatchup Resolve(
        TeamDefinition offenseTeam,
        PlayDefinition offense,
        TeamDefinition defenseTeam,
        PlayDefinition defense,
        FatigueTracker? fatigue = null,
        DepthChartOptions? options = null) =>
        ResolveMatchup(offenseTeam, offense, defenseTeam, defense, fatigue, options);

    /// <summary>
    /// Selects the place-kicker: the kicking-attribute holder with the strongest accuracy, consistency and
    /// technique profile. Ties fall to depth order and then player id.
    /// </summary>
    public static RosterPlayerDefinition SelectKickerPlayer(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);
        RosterPlayerDefinition[] specialists = [.. team.Roster.Where(player => player.Kicker is not null)];
        if (specialists.Length == 0)
        {
            throw new InvalidDataException($"Team '{team.Id}' has no player with kicking attributes.");
        }

        return specialists
            .OrderByDescending(player => TeamValidator.KickerScore(player.Kicker!))
            .ThenBy(player => player.DepthOrder)
            .ThenBy(player => player.PlayerId.Value)
            .First();
    }

    /// <summary>
    /// Selects the punter. A separate specialist is preferred by excluding the place-kicker whenever the
    /// roster carries more than one kicking-attribute holder; a lone hybrid specialist remains usable.
    /// </summary>
    public static RosterPlayerDefinition SelectPunterPlayer(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);
        RosterPlayerDefinition kicker = SelectKickerPlayer(team);
        RosterPlayerDefinition[] specialists = [.. team.Roster.Where(player => player.Kicker is not null)];
        RosterPlayerDefinition[] punters =
        [
            .. specialists.Where(player => player.PlayerId != kicker.PlayerId)
        ];
        if (punters.Length == 0)
        {
            punters = specialists;
        }

        return punters
            .OrderByDescending(player => TeamValidator.PunterScore(player.Kicker!))
            .ThenBy(player => player.DepthOrder)
            .ThenBy(player => player.PlayerId.Value)
            .First();
    }

    private static RosterPlayerDefinition[] CandidatesFor(
        TeamDefinition team, PositionRole role, Dictionary<PositionRole, RosterPlayerDefinition[]> cache)
    {
        if (cache.TryGetValue(role, out RosterPlayerDefinition[]? cached))
        {
            return cached;
        }

        PositionRole[] roles = role switch
        {
            PositionRole.Fullback => FullbackRoles,
            PositionRole.TightEnd => TightEndRoles,
            PositionRole.Linebacker => LinebackerRoles,
            _ => [role]
        };
        RosterPlayerDefinition[] candidates =
        [
            .. roles.SelectMany(candidateRole => team.Roster
                .Where(player => player.PrimaryRole == candidateRole)
                .OrderBy(player => player.DepthOrder)
                .ThenBy(player => player.PlayerId.Value))
        ];
        if (candidates.Length == 0)
        {
            throw new InvalidDataException($"Team '{team.Id}' has no available {role} players for the play.");
        }

        cache.Add(role, candidates);
        return candidates;
    }

    private static RosterPlayerDefinition SelectPlayer(
        RosterPlayerDefinition[] candidates,
        int preferredIndex,
        HashSet<PlayerId> used,
        FatigueTracker? fatigue,
        float threshold,
        PositionRole role)
    {
        float mostRestedFatigue = float.MaxValue;
        RosterPlayerDefinition? mostRested = null;
        RosterPlayerDefinition? fallbackUnavailable = null;
        for (int step = 0; step < candidates.Length; step++)
        {
            RosterPlayerDefinition candidate = candidates[(preferredIndex + step) % candidates.Length];
            if (used.Contains(candidate.PlayerId))
            {
                continue;
            }

            if (fatigue is not null && fatigue.IsUnavailable(candidate.PlayerId, out _))
            {
                fallbackUnavailable ??= candidate;
                continue;
            }

            float candidateFatigue = fatigue?.GetFatigue(candidate.PlayerId) ?? 0f;
            if (candidateFatigue < threshold)
            {
                return candidate;
            }

            if (mostRested is null || candidateFatigue < mostRestedFatigue ||
                (candidateFatigue == mostRestedFatigue &&
                 candidate.PlayerId.Value < mostRested.PlayerId.Value))
            {
                mostRested = candidate;
                mostRestedFatigue = candidateFatigue;
            }
        }

        return mostRested ?? fallbackUnavailable ?? throw new InvalidDataException(
            $"Team has no unused {role} player for this play; the depth chart is incomplete.");
    }

    private static DepthChartSubstitution CreateSubstitution(
        int slot,
        PositionRole slotRole,
        RosterPlayerDefinition starter,
        RosterPlayerDefinition activePlayer,
        FatigueTracker? fatigue,
        float threshold)
    {
        float starterFatigue = fatigue?.GetFatigue(starter.PlayerId) ?? 0f;
        float starterWear = fatigue?.GetWear(starter.PlayerId) ?? 0f;
        float activeFatigue = fatigue?.GetFatigue(activePlayer.PlayerId) ?? 0f;
        string? unavailReason = null;
        bool unavailable = fatigue is not null && fatigue.IsUnavailable(starter.PlayerId, out unavailReason);

        DepthChartSubstitutionReason reason = unavailable
            ? DepthChartSubstitutionReason.InjuryUnavailable
            : starterFatigue >= threshold && starterWear >= 0.20f
                ? DepthChartSubstitutionReason.CumulativeWear
                : starterFatigue >= threshold
                    ? DepthChartSubstitutionReason.FatigueRotation
                    : DepthChartSubstitutionReason.MultiSlotDepth;

        int starterStaminaPct = Math.Clamp((int)MathF.Round((1f - starterFatigue) * 100f), 0, 100);
        int activeStaminaPct = Math.Clamp((int)MathF.Round((1f - activeFatigue) * 100f), 0, 100);
        int wearPct = Math.Clamp((int)MathF.Round(starterWear * 100f), 0, 100);
        string reasonText = reason switch
        {
            DepthChartSubstitutionReason.InjuryUnavailable => string.IsNullOrWhiteSpace(unavailReason)
                ? "unavailable"
                : unavailReason,
            DepthChartSubstitutionReason.CumulativeWear => string.Create(
                CultureInfo.InvariantCulture, $"wear {wearPct}% / stm {starterStaminaPct}%"),
            DepthChartSubstitutionReason.FatigueRotation => string.Create(
                CultureInfo.InvariantCulture, $"fatigue (stm {starterStaminaPct}%)"),
            _ => "depth rotation"
        };
        string summary = string.Create(CultureInfo.InvariantCulture,
            $"#{activePlayer.JerseyNumber} {activePlayer.Name} in for #{starter.JerseyNumber} {starter.Name} ({reasonText}; active {activeStaminaPct}%)");
        return new DepthChartSubstitution(
            slot,
            slotRole,
            starter,
            activePlayer,
            reason,
            starterFatigue,
            starterWear,
            activeFatigue,
            summary);
    }
}

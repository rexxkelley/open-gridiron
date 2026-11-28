// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Authoritative per-role athletic, contact, catching, quarterback, and cognitive capability profiles,
/// with deterministic resolution of optional match-start <see cref="SlotAbilityOverride"/> entries.
/// </summary>
internal static class RoleAbilityProfiles
{
    private static readonly CatchAttributes ReceiverCatch = new(Hands: 0.86f, ReachMeters: 0.96f, Tracking: 0.88f);
    private static readonly CatchAttributes TightEndCatch = new(Hands: 0.82f, ReachMeters: 0.96f, Tracking: 0.84f);
    private static readonly CatchAttributes RunningBackCatch = new(Hands: 0.78f, ReachMeters: 0.90f, Tracking: 0.80f);
    private static readonly CatchAttributes QuarterbackCatch = new(Hands: 0.65f, ReachMeters: 0.86f, Tracking: 0.72f);
    private static readonly CatchAttributes CornerbackCatch = new(Hands: 0.16f, ReachMeters: 0.92f, Tracking: 0.80f);
    private static readonly CatchAttributes SafetyCatch = new(Hands: 0.19f, ReachMeters: 0.94f, Tracking: 0.82f);
    private static readonly CatchAttributes LinebackerCatch = new(Hands: 0.10f, ReachMeters: 0.86f, Tracking: 0.70f);
    private static readonly CatchAttributes LinemanCatch = new(Hands: 0.12f, ReachMeters: 0.80f, Tracking: 0.55f);

    private static readonly PlayerIntelligenceProfile QuarterbackIntelligence = new(
        Awareness: 0.78f, ReactionSpeed: 0.78f, RiskTolerance: 0.50f, Vision: 0.80f, TechniqueDiscipline: 0.80f);

    private static readonly PlayerIntelligenceProfile ReceiverIntelligence = new(
        Awareness: 0.78f, ReactionSpeed: 0.82f, RiskTolerance: 0.50f, Vision: 0.80f, TechniqueDiscipline: 0.80f);

    private static readonly PlayerIntelligenceProfile RunningBackIntelligence = new(
        Awareness: 0.76f, ReactionSpeed: 0.78f, RiskTolerance: 0.55f, Vision: 0.82f, TechniqueDiscipline: 0.78f);

    private static readonly PlayerIntelligenceProfile TightEndIntelligence = new(
        Awareness: 0.76f, ReactionSpeed: 0.74f, RiskTolerance: 0.45f, Vision: 0.76f, TechniqueDiscipline: 0.80f);

    private static readonly PlayerIntelligenceProfile OffensiveLineIntelligence = new(
        Awareness: 0.76f, ReactionSpeed: 0.74f, RiskTolerance: 0.35f, Vision: 0.72f, TechniqueDiscipline: 0.82f);

    private static readonly PlayerIntelligenceProfile EdgeRusherIntelligence = new(
        Awareness: 0.76f, ReactionSpeed: 0.80f, RiskTolerance: 0.55f, Vision: 0.74f, TechniqueDiscipline: 0.78f);

    private static readonly PlayerIntelligenceProfile DefensiveTackleIntelligence = new(
        Awareness: 0.74f, ReactionSpeed: 0.74f, RiskTolerance: 0.50f, Vision: 0.72f, TechniqueDiscipline: 0.78f);

    private static readonly PlayerIntelligenceProfile LinebackerIntelligence = new(
        Awareness: 0.78f, ReactionSpeed: 0.78f, RiskTolerance: 0.50f, Vision: 0.78f, TechniqueDiscipline: 0.80f);

    private static readonly PlayerIntelligenceProfile CornerbackIntelligence = new(
        Awareness: 0.80f, ReactionSpeed: 0.82f, RiskTolerance: 0.50f, Vision: 0.78f, TechniqueDiscipline: 0.82f);

    private static readonly PlayerIntelligenceProfile SafetyIntelligence = new(
        Awareness: 0.82f, ReactionSpeed: 0.80f, RiskTolerance: 0.45f, Vision: 0.82f, TechniqueDiscipline: 0.84f);

    internal readonly record struct ResolvedRoster(
        PlaySlot[] Slots,
        PlayAssignment[] Assignments,
        PlayerPhysicalProperties[] Physicals,
        ContactAttributes[] Contacts,
        CatchAttributes[] Catches,
        QuarterbackAttributes Quarterback,
        PlayerIntelligenceProfile[] Intelligence,
        CoverageShell EffectiveShell);

    internal static PlayerPhysicalProperties PhysicalFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Quarterback => LocomotionProfiles.Quarterback,
        PositionRole.RunningBack or PositionRole.Fullback => LocomotionProfiles.RunningBack,
        PositionRole.Receiver => LocomotionProfiles.WideReceiver,
        PositionRole.TightEnd => LocomotionProfiles.TightEnd,
        PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => LocomotionProfiles.OffensiveLineman,
        PositionRole.End => LocomotionProfiles.EdgeRusher,
        PositionRole.DefensiveTackle => LocomotionProfiles.DefensiveTackle,
        PositionRole.Linebacker => LocomotionProfiles.Linebacker,
        PositionRole.Cornerback => LocomotionProfiles.Cornerback,
        PositionRole.Safety => LocomotionProfiles.Safety,
        _ => offense ? LocomotionProfiles.WideReceiver : LocomotionProfiles.Cornerback
    };

    internal static ContactAttributes ContactFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Quarterback => ContactProfiles.Quarterback,
        PositionRole.RunningBack or PositionRole.Fullback => ContactProfiles.RunningBack,
        PositionRole.Receiver => ContactProfiles.WideReceiver,
        PositionRole.TightEnd => ContactProfiles.TightEnd,
        PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => ContactProfiles.OffensiveLineman,
        PositionRole.End => ContactProfiles.EdgeRusher,
        PositionRole.DefensiveTackle => ContactProfiles.DefensiveLineman,
        PositionRole.Linebacker => ContactProfiles.Linebacker,
        PositionRole.Cornerback => ContactProfiles.Cornerback,
        PositionRole.Safety => ContactProfiles.Safety,
        _ => offense ? ContactProfiles.WideReceiver : ContactProfiles.Cornerback
    };

    internal static CatchAttributes CatchFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Receiver => ReceiverCatch,
        PositionRole.TightEnd => TightEndCatch,
        PositionRole.RunningBack or PositionRole.Fullback => RunningBackCatch,
        PositionRole.Quarterback => QuarterbackCatch,
        PositionRole.Cornerback => CornerbackCatch,
        PositionRole.Safety => SafetyCatch,
        PositionRole.Linebacker => LinebackerCatch,
        PositionRole.Center or PositionRole.Guard or PositionRole.Tackle or
            PositionRole.End or PositionRole.DefensiveTackle => LinemanCatch,
        _ => offense ? ReceiverCatch : CornerbackCatch
    };

    internal static PlayerIntelligenceProfile IntelligenceFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Quarterback => QuarterbackIntelligence,
        PositionRole.Receiver => ReceiverIntelligence,
        PositionRole.RunningBack or PositionRole.Fullback => RunningBackIntelligence,
        PositionRole.TightEnd => TightEndIntelligence,
        PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => OffensiveLineIntelligence,
        PositionRole.End => EdgeRusherIntelligence,
        PositionRole.DefensiveTackle => DefensiveTackleIntelligence,
        PositionRole.Linebacker => LinebackerIntelligence,
        PositionRole.Cornerback => CornerbackIntelligence,
        PositionRole.Safety => SafetyIntelligence,
        _ => offense ? ReceiverIntelligence : CornerbackIntelligence
    };

    /// <summary>
    /// Canonicalizes offensive and defensive slots/assignments by slot index and resolves every participant's
    /// physical, contact, catch, quarterback, and intelligence capabilities with optional overrides applied.
    /// </summary>
    internal static ResolvedRoster Resolve(PlayOptions options)
    {
        int offenseCount = options.Offense.Slots.Count;
        // Strength alignment (#20) reflects eligible defenses before slots are mapped onto the roster.
        PlayDefinition defense = DefensiveStrength.AlignDefense(options, out _);
        int totalCount = offenseCount + defense.Slots.Count;

        var slots = new PlaySlot[totalCount];
        var assignments = new PlayAssignment[totalCount];
        var physicals = new PlayerPhysicalProperties[totalCount];
        var contacts = new ContactAttributes[totalCount];
        var catches = new CatchAttributes[totalCount];
        var intelligence = new PlayerIntelligenceProfile[totalCount];
        QuarterbackAttributes quarterback = QuarterbackAttributes.Reference;

        PlaySlot[] sortedOffenseSlots = SortSlots(options.Offense.Slots);
        PlaySlot[] sortedDefenseSlots = SortSlots(defense.Slots);

        for (int i = 0; i < sortedOffenseSlots.Length; i++)
        {
            PlaySlot source = sortedOffenseSlots[i];
            PlayAssignment assignment = FindAssignment(options.Offense.Assignments, source.Slot);
            int rosterIndex = i;
            slots[rosterIndex] = new PlaySlot(rosterIndex, source.Role, source.AlignmentMeters, source.Eligible);
            assignments[rosterIndex] = assignment with
            {
                Slot = rosterIndex,
                TargetSlot = assignment.TargetSlot < 0 ? -1 : assignment.TargetSlot
            };
            physicals[rosterIndex] = PhysicalFor(source.Role, offense: true);
            contacts[rosterIndex] = ContactFor(source.Role, offense: true);
            catches[rosterIndex] = CatchFor(source.Role, offense: true);
            intelligence[rosterIndex] = IntelligenceFor(source.Role, offense: true);
        }

        for (int i = 0; i < sortedDefenseSlots.Length; i++)
        {
            PlaySlot source = sortedDefenseSlots[i];
            PlayAssignment assignment = FindAssignment(defense.Assignments, source.Slot);
            int rosterIndex = offenseCount + i;
            slots[rosterIndex] = new PlaySlot(rosterIndex, source.Role, source.AlignmentMeters, source.Eligible);
            assignments[rosterIndex] = assignment with
            {
                Slot = rosterIndex,
                TargetSlot = assignment.TargetSlot < 0 ? -1 : assignment.TargetSlot
            };
            physicals[rosterIndex] = PhysicalFor(source.Role, offense: false);
            contacts[rosterIndex] = ContactFor(source.Role, offense: false);
            catches[rosterIndex] = CatchFor(source.Role, offense: false);
            intelligence[rosterIndex] = IntelligenceFor(source.Role, offense: false);
        }

        if (options.AbilityOverrides is not null)
        {
            foreach (SlotAbilityOverride entry in options.AbilityOverrides)
            {
                if (entry.Slot < 0 || entry.Slot >= totalCount)
                {
                    continue;
                }

                if (entry.Physical is not null)
                {
                    physicals[entry.Slot] = entry.Physical;
                }

                if (entry.Contact is not null)
                {
                    contacts[entry.Slot] = entry.Contact;
                }

                if (entry.Catch is not null)
                {
                    catches[entry.Slot] = entry.Catch;
                }

                if (entry.Intelligence is not null)
                {
                    intelligence[entry.Slot] = entry.Intelligence;
                }

                if (entry.Slot == 0 && entry.Quarterback is not null)
                {
                    quarterback = entry.Quarterback;
                }
            }
        }

        CoverageShell effectiveShell = options.Defense.Shell ?? options.Shell;
        return new ResolvedRoster(
            slots, assignments, physicals, contacts, catches, quarterback, intelligence, effectiveShell);
    }

    private static PlaySlot[] SortSlots(IReadOnlyList<PlaySlot> source)
    {
        var ordered = new PlaySlot[source.Count];
        for (int i = 0; i < source.Count; i++)
        {
            ordered[i] = source[i];
        }

        Array.Sort(ordered, static (a, b) => a.Slot.CompareTo(b.Slot));
        return ordered;
    }

    private static PlayAssignment FindAssignment(IReadOnlyList<PlayAssignment> assignments, int slot)
    {
        for (int i = 0; i < assignments.Count; i++)
        {
            if (assignments[i].Slot == slot)
            {
                return assignments[i];
            }
        }

        throw new ArgumentException($"Missing assignment for play slot {slot}.");
    }
}

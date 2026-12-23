// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.IO;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>Where one receiver and the man over him are. Ticks count from the snap.</summary>
internal readonly record struct PressState(
    PressPhase Phase, int Since, int Contact, JamKind Jam, ReleaseHands Hands, PressOutcome Outcome, float Margin, int Until,
    bool Replaced, bool Holding);

/// <summary>
/// The contest at the line between a receiver and a press defender: how the defender lines up, when he sees the receiver
/// move, whether his hands land, and what that does to both of them. A jam moves the two bodies and nothing else: the
/// route goes on from wherever the receiver ends up, so its timing and the quarterback's read follow by themselves.
/// Everything is in play coordinates (+X downfield, +Y the offense's left). Only for plays with
/// <see cref="PlayOptions.SkilledMovement"/>.
/// </summary>
internal sealed class PressCoverage
{
    /// <summary>From the start of a jam until the hands land.</summary>
    internal const int JamTicks = 7;

    /// <summary>A defender lets go before the receiver is this deep; contact ends at five yards.</summary>
    internal const float ReleaseDepthMeters = 4.3f;

    private const float ArmShare = 0.92f;
    private const float PressGapMeters = 1.15f;
    private const float BailGapMeters = 1.3f;
    private const float SoftGapMeters = 2.3f;
    private const float CatchGapMeters = 3.9f;
    private const float ShadeMeters = 0.35f;
    // Lined up closer than this and nearly in front of him, a man defender is pressing, whoever put him there.
    private const float HandsOnGapMeters = 1.9f;
    private const float InFrontMeters = 1.1f;
    private const float DetachedMeters = 4.9f;
    private const float StackMeters = 1.7f;
    private const float BesideMeters = 0.95f;
    private const int BailTicks = 34;
    private const int LongestTicks = 110;

    private sealed record Pair(
        int Defender, int Receiver, PressTechnique Technique, PressLeverage Leverage, float Shade, ReleaseFootwork Footwork,
        ReleaseHands? AskedHands, int Side, bool Route, int Reaction, int Patience, bool Bites, float Skill, float Reach, float Discipline, ulong Seed);

    private readonly Pair[] _pairs;
    private readonly PlayerPhysicalProperties[] _physicals;
    private readonly PlayerId[] _players;
    private ImmutableArray<PressState> _published;
    private PressSnapshot[]? _rows;

    private PressCoverage(Pair[] pairs, PlayerPhysicalProperties[] physicals, PlayerId[] players)
    {
        _pairs = pairs;
        _physicals = physicals;
        _players = players;
    }

    internal ImmutableArray<PressState> Initial => [.. new PressState[_pairs.Length]];

    // ---- Lining up ----

    private readonly record struct Match(int Defender, int Receiver, PressTechnique Technique, PressLeverage Leverage);

    /// <summary>The called alignment with the press defenders walked up to their receivers.</summary>
    internal static PlayDefinition Align(PlayOptions options, PlayDefinition called)
    {
        if (!options.SkilledMovement)
        {
            return called;
        }

        List<Match> matches = Matches(options, called);
        if (matches.Count == 0)
        {
            return called;
        }

        PlayDefinition offense = PlayDrill.OffenseForField(options);
        PlaySlot[] slots = [.. called.Slots];
        foreach (Match match in matches)
        {
            Vector2 receiver = At(offense, match.Receiver);
            int index = Array.FindIndex(slots, slot => slot.Slot == match.Defender);
            slots[index] = slots[index] with { AlignmentMeters = Spot(receiver, match) };
        }

        return called with { Slots = slots };
    }

    private static Vector2 Spot(Vector2 receiver, Match match) => new(
        MathF.Max(PreSnapReposition.NeutralZoneFrontMeters + 0.25f, receiver.X + match.Technique switch
        {
            PressTechnique.Press => PressGapMeters,
            PressTechnique.Bail => BailGapMeters,
            PressTechnique.SoftPress => SoftGapMeters,
            _ => CatchGapMeters
        }),
        receiver.Y + Shade(match.Leverage, receiver.Y));

    private static float Shade(PressLeverage leverage, float receiverY) => leverage switch
    {
        PressLeverage.Inside => -Outside(receiverY) * ShadeMeters,
        PressLeverage.Outside => Outside(receiverY) * ShadeMeters,
        _ => 0f
    };

    private static float Outside(float y) => y >= 0f ? 1f : -1f;

    private static Vector2 At(PlayDefinition play, int slot) => play.Slots.First(entry => entry.Slot == slot).AlignmentMeters;

    /// <summary>
    /// Who presses whom. It follows from the call, the split, the help behind and the two men, with a roll for what a
    /// defense does not show every time.
    /// </summary>
    private static List<Match> Matches(PlayOptions options, PlayDefinition called)
    {
        var matches = new List<Match>();
        PressLook? look = options.Press;
        if (look is { Off: true } || !options.UsesFullField && look is null || !DefensiveStrength.IsEligible(called))
        {
            return matches;
        }

        PlayDefinition offense = PlayDrill.OffenseForField(options);
        int moved = options.Offense.Motion is { Count: > 0 } motion ? motion[0].Slot : -1;
        int help = called.Assignments.Count(static job => job.Kind == AssignmentKind.ZoneCover && job.ZoneCenter.X >= 10f);
        CoverageShell shell = called.Shell ?? options.Shell;
        float toGoal = (float)FieldDimensions.Reference.GoalLineXMeters - options.LineOfScrimmageXMeters * options.AttackSign;
        foreach (PlaySlot slot in called.Slots.OrderBy(static slot => slot.Slot))
        {
            PlayAssignment job = called.Assignments.First(entry => entry.Slot == slot.Slot);
            if (slot.Role is not (PositionRole.Cornerback or PositionRole.Safety))
            {
                continue;
            }

            bool man = job.Kind == AssignmentKind.ManCover && job.TargetSlot > 0;
            bool flat = job.Kind == AssignmentKind.ZoneCover && slot.Role == PositionRole.Cornerback && shell == CoverageShell.Cover2 &&
                job.ZoneCenter.X < 9f && MathF.Abs(job.ZoneCenter.Y) > 7f;
            bool third = job.Kind == AssignmentKind.ZoneCover && slot.Role == PositionRole.Cornerback && shell == CoverageShell.Cover3 &&
                job.ZoneCenter.X >= 10f && MathF.Abs(job.ZoneCenter.Y) > 5f;
            int target = man ? job.TargetSlot : flat || third ? Nearest(offense, slot.AlignmentMeters) : -1;
            if (target < 0 || offense.Slots.FirstOrDefault(entry => entry.Slot == target) is not { Eligible: true } receiver ||
                receiver.Role is not (PositionRole.Receiver or PositionRole.TightEnd) ||
                MathF.Abs(receiver.AlignmentMeters.Y) < DetachedMeters || receiver.AlignmentMeters.X < -2f ||
                matches.Exists(match => match.Receiver == target))
            {
                continue;
            }

            // Behind another man there is nobody to get hands on; the one in front of a stack can be pressed.
            bool stacked = offense.Slots.Any(entry => entry.Slot != target && entry.Role is PositionRole.Receiver or PositionRole.TightEnd &&
                entry.Slot != target && MathF.Abs(entry.AlignmentMeters.Y - receiver.AlignmentMeters.Y) < StackMeters);
            bool front = offense.Slots.All(entry => entry.Slot == target || MathF.Abs(entry.AlignmentMeters.Y - receiver.AlignmentMeters.Y) >= StackMeters ||
                entry.AlignmentMeters.X < receiver.AlignmentMeters.X - 0.4f);
            if (stacked && !front)
            {
                continue;
            }

            float close = slot.AlignmentMeters.X - receiver.AlignmentMeters.X;
            bool shown = man && close < HandsOnGapMeters;
            float chance = shown ? 1f : man ? (toGoal < 6f ? 0.75f : help >= 2 ? 0.65f : help == 1 ? 0.5f : 0.45f) * (close > 6f ? 0.6f : 1f)
                : flat ? 0.5f : 0.22f;
            if (!shown)
            {
                bool inside = offense.Slots.Any(entry => entry.Eligible && entry.Slot != target &&
                    entry.AlignmentMeters.Y * Outside(receiver.AlignmentMeters.Y) > MathF.Abs(receiver.AlignmentMeters.Y) + 0.5f);
                chance *= (inside ? 0.6f : 1f) * (stacked ? 0.45f : 1f) * (moved == target ? 0.35f : 1f) *
                    (receiver.Role == PositionRole.TightEnd ? 0.7f : 1f);
                PlayerPhysicalProperties his = Physical(options, target, receiver.Role, offense: true);
                PlayerPhysicalProperties own = Physical(options, 11 + slot.Slot, slot.Role, offense: false);
                chance += 0.8f * (PressSkill(options, 11 + slot.Slot, slot.Role, own) - ReleaseSkill(options, target, receiver.Role, his)) -
                    0.12f * MathF.Max(0f, his.MaxSprintSpeedMetersPerSecond - own.MaxSprintSpeedMetersPerSecond - 0.15f);
            }

            SplitMix64 roll = Roll(options.AlignmentSeed ?? options.Seed, slot.Slot, 0x51);
            float pick = Unit(ref roll);
            float kind = Unit(ref roll);
            float side = Unit(ref roll);
            if (look?.Technique is null && pick >= chance)
            {
                continue;
            }

            PressTechnique technique = look?.Technique ?? (third ? PressTechnique.Bail
                : moved == target ? PressTechnique.SoftPress
                : flat ? kind < 0.55f ? PressTechnique.SoftPress : PressTechnique.Press
                : help > 0 && kind < 0.10f ? PressTechnique.Bail
                : kind < 0.24f ? PressTechnique.SoftPress
                : kind < 0.33f && !shown && toGoal > 8f ? PressTechnique.Catch
                : PressTechnique.Press);
            PressLeverage leverage = look?.Leverage ?? (side < 0.22f ? PressLeverage.HeadUp
                : flat || third || help == 1 && man ? PressLeverage.Outside : PressLeverage.Inside);
            var match = new Match(slot.Slot, target, technique, leverage);
            Vector2 spot = Spot(receiver.AlignmentMeters, match);
            // Never on top of a teammate or of somebody else's receiver.
            if (called.Slots.Any(entry => entry.Slot != slot.Slot && Vector2.Distance(entry.AlignmentMeters, spot) < DefensiveStrength.MinimumDefenderSpacingMeters) ||
                offense.Slots.Any(entry => entry.Slot != target && Vector2.Distance(entry.AlignmentMeters, spot) < 1f))
            {
                continue;
            }

            matches.Add(match);
        }

        // Taken out last: moving one man by hand must not walk another one up in his place.
        matches.RemoveAll(match => options.DefenderAlignmentOverride?.PlayerId == offense.Slots.Count + match.Defender + 1);
        return matches;
    }

    /// <summary>The outermost detached receiver a corner is standing over.</summary>
    private static int Nearest(PlayDefinition offense, Vector2 corner)
    {
        int best = -1;
        float gap = 3.6f;
        foreach (PlaySlot slot in offense.Slots)
        {
            float away = MathF.Abs(slot.AlignmentMeters.Y - corner.Y);
            if (slot.Eligible && slot.Role is PositionRole.Receiver or PositionRole.TightEnd && away < gap)
            {
                (best, gap) = (slot.Slot, away);
            }
        }

        return best;
    }

    // ---- The two men ----

    internal static PressCoverage? For(PlayOptions options, RoleAbilityProfiles.ResolvedRoster roster, PlayerId[] players)
    {
        if (!options.SkilledMovement)
        {
            return null;
        }

        int offense = options.Offense.Slots.Count;
        List<Match> matches = Matches(options, DefensiveStrength.CalledDefense(options, out _));
        if (options.DefenderAlignmentOverride is { } reposition && options.Press is not { Off: true })
        {
            // Somebody has been moved by hand. If that puts him on his receiver, he plays him there.
            int slot = reposition.PlayerId - 1;
            PlayAssignment job = roster.Assignments[slot];
            if (job.Kind == AssignmentKind.ManCover && job.TargetSlot > 0 && roster.Slots[job.TargetSlot].Eligible)
            {
                Vector2 gap = roster.Slots[slot].AlignmentMeters - roster.Slots[job.TargetSlot].AlignmentMeters;
                float outside = gap.Y * Outside(roster.Slots[job.TargetSlot].AlignmentMeters.Y);
                if (gap.X is > 0.3f and < HandsOnGapMeters && MathF.Abs(gap.Y) < InFrontMeters && !matches.Exists(match => match.Receiver == job.TargetSlot))
                {
                    matches.Add(new Match(slot - offense, job.TargetSlot, PressTechnique.Press,
                        MathF.Abs(outside) < 0.2f ? PressLeverage.HeadUp : outside > 0f ? PressLeverage.Outside : PressLeverage.Inside));
                }
            }
        }

        if (matches.Count == 0)
        {
            return null;
        }

        Pair[] pairs = [.. matches.OrderBy(static match => match.Defender).Select(match => Prepare(options, roster, offense, match))];
        return new PressCoverage(pairs, roster.Physicals, players);
    }

    private static Pair Prepare(PlayOptions options, RoleAbilityProfiles.ResolvedRoster roster, int offense, Match match)
    {
        int defender = offense + match.Defender;
        Vector2 at = roster.Slots[match.Receiver].AlignmentMeters;
        float outside = Outside(at.Y);
        PlayAssignment job = roster.Assignments[match.Receiver];
        PlayerIntelligenceProfile mind = roster.Intelligence[defender];
        SplitMix64 roll = Roll(options.Seed, defender, 0x52);
        float shade = roster.Slots[defender].AlignmentMeters.Y - at.Y;
        bool inward = job.Route is RouteKind.Slant or RouteKind.Dig or RouteKind.Post or RouteKind.Drag;
        bool outward = job.Route is RouteKind.Out or RouteKind.Corner or RouteKind.Flat or RouteKind.Streak;
        float side = inward ? -outside : outward ? outside : shade != 0f ? -MathF.Sign(shade) : Unit(ref roll) < 0.5f ? 1f : -1f;
        float room = (float)FieldDimensions.Reference.SidelineYMeters - (MathF.Abs(at.Y) + options.BallSpotYMeters * options.AttackSign * outside);
        // A streak goes by the open side; nobody goes round a man with the sideline there.
        if (job.Route == RouteKind.Streak && shade * outside > 0.2f && Unit(ref roll) < 0.7f || side == outside && room < 1.6f)
        {
            side = -outside;
        }

        bool shaded = shade * side > 0.2f;
        bool quick = job.Route is RouteKind.Flat or RouteKind.Slant or RouteKind.Drag || job.DepthMeters is > 0f and < 4f;
        bool big = roster.Slots[match.Receiver].Role == PositionRole.TightEnd;
        ReleaseFootwork footwork = options.Press?.Footwork ?? Footwork(ref roll, quick, big, shaded, match.Technique);
        float fooled = (footwork == ReleaseFootwork.Speed ? 0f : 0.62f) - 0.5f * mind.Awareness +
            0.35f * (roster.Intelligence[match.Receiver].TechniqueDiscipline - 0.5f);
        PlayerPhysicalProperties his = roster.Physicals[match.Receiver];
        PlayerPhysicalProperties own = roster.Physicals[defender];
        return new Pair(defender, match.Receiver, match.Technique, match.Leverage, shade, footwork, options.Press?.Hands, side >= 0f ? 1 : -1,
            job.Kind == AssignmentKind.PassRoute && options.Offense.Kind == PlayKind.Pass,
            Reaction: Math.Clamp((int)MathF.Round(14f - 9f * mind.ReactionSpeed + 3f * Unit(ref roll)), 5, 16),
            Patience: Unit(ref roll) < mind.TechniqueDiscipline * 0.55f ? 12 : 2,
            Bites: Unit(ref roll) < fooled,
            Skill: PressSkill(roster.Contacts[defender], mind, own) - ReleaseSkill(roster.Contacts[match.Receiver], roster.Intelligence[match.Receiver], his) +
                Math.Clamp((own.MassKilograms - his.MassKilograms) / 170f, -0.14f, 0.14f),
            Reach: roster.Contacts[defender].TackleReachMeters * ArmShare,
            Discipline: mind.TechniqueDiscipline, Seed: options.Seed);
    }

    private static ReleaseFootwork Footwork(ref SplitMix64 roll, bool quick, bool big, bool shaded, PressTechnique technique)
    {
        // Over a man who is backing off there is nobody to fool.
        float pick = Unit(ref roll);
        if (technique is PressTechnique.Bail or PressTechnique.Catch)
        {
            return pick < 0.8f ? ReleaseFootwork.Speed : ReleaseFootwork.Hesitation;
        }

        if (big)
        {
            return pick < 0.55f ? ReleaseFootwork.Speed : pick < 0.85f ? ReleaseFootwork.Split : ReleaseFootwork.FootFire;
        }

        if (quick)
        {
            return pick < 0.42f ? ReleaseFootwork.Speed : pick < 0.72f ? ReleaseFootwork.Split : ReleaseFootwork.FootFire;
        }

        // With the defender on the side he wants, he has to move him first.
        float straight = shaded ? 0.14f : 0.32f;
        return pick < straight ? ReleaseFootwork.Speed
            : pick < straight + 0.22f ? ReleaseFootwork.FootFire
            : pick < straight + 0.34f ? ReleaseFootwork.Split
            : pick < straight + 0.46f ? ReleaseFootwork.Hesitation
            : pick < straight + 0.46f + (0.54f - straight) * 0.55f ? ReleaseFootwork.Diamond
            : ReleaseFootwork.DoubleMove;
    }

    private static float PressSkill(PlayOptions options, int slot, PositionRole role, PlayerPhysicalProperties physical)
    {
        SlotAbilityOverride? own = options.AbilityOverrides?.FirstOrDefault(entry => entry.Slot == slot);
        return PressSkill(own?.Contact ?? RoleAbilityProfiles.ContactFor(role, offense: false),
            own?.Intelligence ?? RoleAbilityProfiles.IntelligenceFor(role, offense: false), physical);
    }

    private static float ReleaseSkill(PlayOptions options, int slot, PositionRole role, PlayerPhysicalProperties physical)
    {
        SlotAbilityOverride? own = options.AbilityOverrides?.FirstOrDefault(entry => entry.Slot == slot);
        return ReleaseSkill(own?.Contact ?? RoleAbilityProfiles.ContactFor(role, offense: true),
            own?.Intelligence ?? RoleAbilityProfiles.IntelligenceFor(role, offense: true), physical);
    }

    private static PlayerPhysicalProperties Physical(PlayOptions options, int slot, PositionRole role, bool offense) =>
        options.AbilityOverrides?.FirstOrDefault(entry => entry.Slot == slot)?.Physical ?? RoleAbilityProfiles.PhysicalFor(role, offense);

    /// <summary>Getting hands on a receiver and staying in front of him. The reference corner is at 0.75.</summary>
    internal static float PressSkill(ContactAttributes body, PlayerIntelligenceProfile mind, PlayerPhysicalProperties physical) =>
        0.27f * body.Strength + 0.19f * body.Grip + 0.18f * body.Anticipation + 0.18f * mind.TechniqueDiscipline +
        0.18f * Math.Clamp(physical.TurnRateRadiansPerSecond / 10.4f, 0f, 1f);

    /// <summary>Getting off the line against hands. The reference receiver is at 0.75 as well.</summary>
    internal static float ReleaseSkill(ContactAttributes body, PlayerIntelligenceProfile mind, PlayerPhysicalProperties physical) =>
        0.17f * body.Strength + 0.21f * body.Balance + 0.22f * mind.TechniqueDiscipline + 0.10f * body.ShedTechnique +
        0.15f * Math.Clamp(physical.TurnRateRadiansPerSecond / 7.6f, 0f, 1.1f) +
        0.15f * Math.Clamp(physical.AccelerationMetersPerSecondSquared / 6.8f, 0f, 1.1f);

    // ---- Tick by tick ----

    /// <summary>
    /// Moves every pair on by a tick. <paramref name="live"/> is false once the ball has left the quarterback or he has
    /// crossed the line: hands come off then.
    /// </summary>
    internal ImmutableArray<PressState> Step(ImmutableArray<PressState> states, MatchSnapshot play, ContactState contact, int tick,
        bool live, ReadOnlySpan<bool> commanded, ReadOnlySpan<MoveIntent> moves, int attackSign)
    {
        ImmutableArray<PressState>.Builder? next = null;
        for (int i = 0; i < _pairs.Length; i++)
        {
            PressState state = states[i];
            if (state.Phase == PressPhase.Done)
            {
                continue;
            }

            Pair pair = _pairs[i];
            PressState after = Step(pair, state, play, contact, tick, live, commanded[pair.Defender],
                new Vector2(moves[pair.Defender].Longitudinal, moves[pair.Defender].Lateral) * attackSign, moves[pair.Defender].KeepFacing);
            if (after != state)
            {
                (next ??= states.ToBuilder())[i] = after;
            }
        }

        return next?.MoveToImmutable() ?? states;
    }

    private static PressState Step(Pair pair, PressState state, MatchSnapshot play, ContactState contact, int tick, bool live, bool commanded,
        Vector2 stick, bool square)
    {
        PlayerSnapshot receiver = play.Players[pair.Receiver], defender = play.Players[pair.Defender];
        Vector2 his = Planar(receiver.PositionMeters), own = Planar(defender.PositionMeters);
        Vector2 gap = his - own;
        bool touching = state.Phase == PressPhase.Fight;
        if (!live || contact.Statuses[pair.Receiver] != ContactStatus.Open || contact.Statuses[pair.Defender] != ContactStatus.Open ||
            tick > LongestTicks || !pair.Route && tick >= pair.Reaction)
        {
            return state with { Phase = PressPhase.Done, Since = tick, Outcome = state.Outcome == PressOutcome.None ? PressOutcome.Broken : state.Outcome, Holding = false };
        }

        switch (state.Phase)
        {
            case PressPhase.Set:
                bool seen = tick >= pair.Reaction && (pair.Technique != PressTechnique.Catch || gap.X > -2.4f);
                return seen ? state with { Phase = PressPhase.Mirror, Since = tick } : state;

            case PressPhase.Mirror:
                if (pair.Technique == PressTechnique.Bail)
                {
                    return tick - state.Since >= BailTicks || gap.X > -0.6f
                        ? state with { Phase = PressPhase.Done, Since = tick } : state;
                }

                if (gap.X > 0.2f || his.X > ReleaseDepthMeters)
                {
                    return state with { Phase = PressPhase.Done, Since = tick, Outcome = PressOutcome.Avoided };
                }

                // He throws his hands when they will reach. A patient man waits until the receiver has chosen a side.
                Vector2 coming = gap + (Planar(receiver.VelocityMetersPerSecond) - Planar(defender.VelocityMetersPerSecond)) * (JamTicks / 60f);
                bool ready = commanded ? square || stick.LengthSquared() > 0.09f && Vector2.Dot(stick, gap) > 0.2f * stick.Length() * gap.Length()
                    : tick >= pair.Reaction + pair.Patience;
                if (!ready || coming.Length() > pair.Reach || coming.X > 0.15f || his.X > ReleaseDepthMeters - 0.7f)
                {
                    return state;
                }

                float across = gap.Y * Outside(his.Y);
                JamKind jam = MathF.Abs(coming.Y) < 0.33f && pair.Technique != PressTechnique.SoftPress ? JamKind.TwoHand
                    : across > 0f ? JamKind.OutsideHand : JamKind.InsideHand;
                return state with { Phase = PressPhase.Jam, Since = tick, Contact = tick + JamTicks, Jam = jam };

            case PressPhase.Jam:
                if (tick < state.Contact)
                {
                    return state;
                }

                return gap.Length() > pair.Reach + 0.1f || gap.X > 0.25f || MathF.Abs(gap.Y) > 0.86f || Slips(pair, receiver, defender, tick)
                    ? state with { Phase = PressPhase.Recover, Since = tick, Outcome = PressOutcome.Missed, Until = tick + 14 + (int)(10f * (1f - pair.Discipline)) }
                    : Land(pair, state, receiver, gap, tick);

            case PressPhase.Fight:
                // Past his shoulder there is nothing left to hold.
                bool by = gap.X > 0.15f || MathF.Abs(gap.Y) > 0.92f || gap.Length() > pair.Reach + 0.35f;
                if (state.Holding)
                {
                    return tick >= state.Until || gap.Length() > pair.Reach + 0.55f
                        ? state with { Phase = PressPhase.Recover, Since = tick, Until = tick + 8, Holding = false } : state;
                }

                if (his.X > ReleaseDepthMeters + 0.5f * (1f - pair.Discipline))
                {
                    return state with { Phase = PressPhase.Recover, Since = tick, Outcome = PressOutcome.Even, Until = tick + 5 };
                }

                if (tick < state.Until && !by)
                {
                    return state;
                }

                return Settle(pair, state, by, receiver, gap, tick);

            default:
                return tick >= state.Until ? state with { Phase = PressPhase.Done, Since = tick } : state;
        }
    }

    /// <summary>He reached for where the receiver was going to be, and the receiver went somewhere else.</summary>
    private static bool Slips(Pair pair, PlayerSnapshot receiver, PlayerSnapshot defender, int tick)
    {
        SplitMix64 roll = Roll(pair.Seed, pair.Defender, 0x40 + tick);
        float across = MathF.Abs(receiver.VelocityMetersPerSecond.Y - defender.VelocityMetersPerSecond.Y);
        return Unit(ref roll) < 0.04f + 0.075f * MathF.Max(0f, across - 0.4f) + (pair.Bites ? 0.14f : 0f) - 0.5f * pair.Skill;
    }

    /// <summary>The hands are on him. How it stands, and for how long, comes from the two men and how they met.</summary>
    private static PressState Land(Pair pair, PressState state, PlayerSnapshot receiver, Vector2 gap, int tick)
    {
        SplitMix64 roll = Roll(pair.Seed, pair.Defender, 0x60 + tick);
        ReleaseHands hands = pair.AskedHands ?? Answer(ref roll, state.Jam, pair.Skill);
        float ahead = gap.Y * pair.Side; // how far he is already past on his side
        float speed = MathF.Max(0f, receiver.VelocityMetersPerSecond.X);
        float margin = 1.2f * pair.Skill / (1f + 2.2f * MathF.Abs(pair.Skill)) + 0.12f // a mismatch counts, up to a point
            - 0.30f * MathF.Max(0f, ahead) + 0.12f * MathF.Max(0f, -ahead)
            + 0.22f * pair.Shade * pair.Side
            - (pair.Bites && tick < DriveTick(pair.Footwork) + 14 ? 0.17f : 0f)
            - 0.028f * MathF.Max(0f, speed - 1.5f)
            + (state.Jam == JamKind.TwoHand ? 0.04f : -0.02f)
            + (hands, state.Jam) switch
            {
                (ReleaseHands.Swim, JamKind.TwoHand) => 0.05f,
                (ReleaseHands.Swim, _) => -0.07f,
                (ReleaseHands.Rip, JamKind.TwoHand) => -0.05f,
                (ReleaseHands.Rip, _) => -0.02f,
                (ReleaseHands.Swipe, JamKind.TwoHand) => -0.03f,
                (ReleaseHands.Swipe, _) => -0.06f,
                (ReleaseHands.Power, _) => 0.10f * MathF.Sign(pair.Skill),
                _ => 0.07f
            }
            - (state.Replaced ? 0.06f : 0f)
            + 0.42f * (Unit(ref roll) + Unit(ref roll) - 1f);
        int hold = Math.Clamp((int)MathF.Round(8f + 62f * (margin + 0.04f)), 6, 34);
        return state with { Phase = PressPhase.Fight, Since = tick, Contact = tick, Hands = hands, Margin = margin, Until = tick + hold };
    }

    private static ReleaseHands Answer(ref SplitMix64 roll, JamKind jam, float skill)
    {
        float pick = Unit(ref roll);
        return jam == JamKind.TwoHand
            ? pick < 0.34f ? ReleaseHands.Swipe : pick < 0.62f ? ReleaseHands.Rip : pick < 0.74f ? ReleaseHands.Swim
                : skill < 0.02f || pick < 0.80f ? ReleaseHands.Power : ReleaseHands.None
            : pick < 0.40f ? ReleaseHands.Swipe : pick < 0.68f ? ReleaseHands.Swim : pick < 0.88f ? ReleaseHands.Rip : ReleaseHands.None;
    }

    private static PressState Settle(Pair pair, PressState state, bool by, PlayerSnapshot receiver, Vector2 gap, int tick)
    {
        SplitMix64 roll = Roll(pair.Seed, pair.Defender, 0xA0 + tick);
        if (state.Margin is > -0.05f and < 0.1f && !by && !state.Replaced && Unit(ref roll) < 0.45f)
        {
            // Nobody has it yet: he gets a second pair of hands on him.
            return Land(pair, state with { Replaced = true }, receiver, gap, tick);
        }

        PressOutcome outcome = state.Margin < -0.2f ? PressOutcome.CleanRelease
            : state.Margin < -0.05f || by && state.Margin < 0.1f ? PressOutcome.ReceiverLeverage
            : state.Margin < 0.1f ? PressOutcome.Even
            : state.Margin < 0.26f ? PressOutcome.Redirected : PressOutcome.Pinned;
        if (outcome is PressOutcome.CleanRelease or PressOutcome.ReceiverLeverage && Unit(ref roll) < 0.045f * (1.45f - pair.Discipline))
        {
            return state with { Since = tick, Holding = true, Outcome = outcome, Until = tick + 12 + (int)(12f * Unit(ref roll)) };
        }

        int rest = outcome switch
        {
            PressOutcome.CleanRelease => 12,
            PressOutcome.ReceiverLeverage => 7,
            PressOutcome.Redirected => 6,
            PressOutcome.Pinned => 11,
            _ => 3
        };
        return state with { Phase = PressPhase.Recover, Since = tick, Outcome = outcome, Until = tick + rest };
    }

    /// <summary>The tick on which a release stops faking and goes.</summary>
    internal static int DriveTick(ReleaseFootwork footwork) => footwork switch
    {
        ReleaseFootwork.FootFire => 17,
        ReleaseFootwork.Split => 9,
        ReleaseFootwork.Hesitation => 19,
        ReleaseFootwork.Diamond => 15,
        ReleaseFootwork.DoubleMove => 21,
        _ => 0
    };

    /// <summary>Overrides the two men's plans while they are busy with each other.</summary>
    internal void Steer(ImmutableArray<PressState> states, MatchSnapshot play, int tick, MoveIntent[] moves, ContactIntent[] contacts,
        ReadOnlySpan<bool> commanded)
    {
        for (int i = 0; i < _pairs.Length; i++)
        {
            Pair pair = _pairs[i];
            PressState state = states[i];
            if (state.Phase == PressPhase.Done)
            {
                continue;
            }

            PlayerSnapshot receiver = play.Players[pair.Receiver], defender = play.Players[pair.Defender];
            if (pair.Route && !commanded[pair.Receiver] && Release(pair, state, receiver, defender, tick) is { } release)
            {
                moves[pair.Receiver] = release;
            }

            if (!commanded[pair.Defender] && Cover(pair, state, receiver, defender, tick) is { } cover)
            {
                moves[pair.Defender] = cover;
                contacts[pair.Defender] = default;
            }
        }
    }

    private static MoveIntent? Release(Pair pair, PressState state, PlayerSnapshot receiver, PlayerSnapshot defender, int tick)
    {
        Vector2 his = Planar(receiver.PositionMeters), own = Planar(defender.PositionMeters);
        // He knows only what he sees: a man on him, or one who has gone.
        if (pair.Technique == PressTechnique.Bail && state.Phase != PressPhase.Set || own.X < his.X - 0.1f && state.Phase != PressPhase.Fight)
        {
            return null;
        }

        if (state.Phase == PressPhase.Recover && state.Outcome is PressOutcome.Redirected or PressOutcome.Pinned)
        {
            // Off balance: he has to gather his feet before he can go again.
            return Toward(his, own + new Vector2(0.6f, -pair.Side * BesideMeters), state.Outcome == PressOutcome.Pinned ? 0.3f : 0.55f, sprint: false);
        }

        if (tick < DriveTick(pair.Footwork) && own.X - his.X < 2.6f)
        {
            float side = pair.Side;
            return pair.Footwork switch
            {
                ReleaseFootwork.FootFire => new MoveIntent(0.26f, side * (tick / 5 % 2 == 0 ? -0.24f : 0.24f), false),
                ReleaseFootwork.Split => new MoveIntent(0.34f, 0f, false),
                ReleaseFootwork.Hesitation => tick < 10 ? new MoveIntent(0.8f, side * 0.15f, false) : new MoveIntent(0.16f, 0f, false),
                ReleaseFootwork.Diamond => new MoveIntent(0.5f, -side * 0.72f, false),
                _ => new MoveIntent(0.42f, tick < 7 ? side * 0.6f : tick < 14 ? -side * 0.72f : side * 0.6f, false)
            };
        }

        // By his shoulder, not through him.
        return Toward(his, own + new Vector2(own.X - his.X > 2.4f ? -0.6f : 0.35f, pair.Side * BesideMeters), 1f, sprint: true);
    }

    private MoveIntent? Cover(Pair pair, PressState state, PlayerSnapshot receiver, PlayerSnapshot defender, int tick)
    {
        Vector2 his = Planar(receiver.PositionMeters), own = Planar(defender.PositionMeters);
        Vector2 going = Planar(receiver.VelocityMetersPerSecond);
        PlayerPhysicalProperties physical = _physicals[pair.Defender];
        switch (state.Phase)
        {
            case PressPhase.Set:
                return new MoveIntent(0f, 0f, false, KeepFacing: true);

            case PressPhase.Mirror when pair.Technique == PressTechnique.Bail:
                return new MoveIntent(1f, 0.12f * Math.Clamp(his.Y + pair.Shade - own.Y, -1f, 1f), true);

            case PressPhase.Recover when state.Outcome is PressOutcome.Missed or PressOutcome.CleanRelease or PressOutcome.ReceiverLeverage:
                // His weight is still going the way he reached; then he turns and runs.
                return tick - state.Since < (state.Until - state.Since) / 3
                    ? new MoveIntent(0f, 0f, false, KeepFacing: true)
                    : Toward(own, his + going * 0.3f, 1f, sprint: true);

            case PressPhase.Recover:
                return null;

            case PressPhase.Jam:
                return Shuffle(physical, new Vector2(pair.Technique == PressTechnique.Press ? -1.1f : 0.5f * going.X, (his.Y - own.Y) * 3f));

            case PressPhase.Fight:
                return Shuffle(physical, new Vector2(Math.Clamp((his.X + 0.72f - own.X) * 5f + 0.7f * MathF.Max(0f, going.X), -1.5f, 4.4f),
                    (his.Y + pair.Shade * 0.3f - own.Y) * 4f + going.Y * 0.6f));

            default:
                // He sees where the receiver was a moment ago. Fooled, he goes with the fake.
                bool fake = pair.Bites && tick < DriveTick(pair.Footwork) + 5;
                float late = fake ? -0.30f : 0.012f * pair.Reaction;
                // From further off he gives ground with the receiver, or he would be run past flat-footed.
                float back = pair.Technique == PressTechnique.Press ? 1f : 1.25f;
                float retreat = pair.Technique == PressTechnique.Press ? going.X > 2f ? 0.7f : 0f : 0.8f * MathF.Max(0f, going.X);
                return Shuffle(physical, new Vector2(
                    Math.Clamp((MathF.Max(own.X, his.X + back) - own.X) * 6f + retreat, -1f, 4.4f),
                    (his.Y - going.Y * late + pair.Shade * 0.6f - own.Y) * 5.5f));
        }
    }

    private static MoveIntent Shuffle(PlayerPhysicalProperties physical, Vector2 wanted)
    {
        // Square to the receiver he moves sideways at two thirds of a run.
        Vector2 stick = wanted / (physical.MaxSpeedMetersPerSecond * 0.6f);
        float length = stick.Length();
        stick = length > 1f ? stick / length : stick;
        return length < 0.03f ? new MoveIntent(0f, 0f, false, KeepFacing: true) : new MoveIntent(stick.X, stick.Y, false, KeepFacing: true);
    }

    private static MoveIntent Toward(Vector2 from, Vector2 to, float effort, bool sprint)
    {
        Vector2 way = to - from;
        float length = way.Length();
        return length < 0.05f ? default : new MoveIntent(way.X / length * effort, way.Y / length * effort, sprint);
    }

    /// <summary>
    /// What hands do to the two bodies: the receiver cannot drive through a man who has him, and gets steered; the
    /// defender gives ground to a stronger one. It changes the proposed poses before the tick's contact is resolved.
    /// </summary>
    internal void Push(ImmutableArray<PressState> states, MatchSnapshot world, PlayerSnapshot[] players, int attackSign, float dt)
    {
        for (int i = 0; i < _pairs.Length; i++)
        {
            PressState state = states[i];
            if (state.Phase != PressPhase.Fight)
            {
                continue;
            }

            Pair pair = _pairs[i];
            Vector2 his = Planar(players[pair.Receiver].VelocityMetersPerSecond), own = Planar(players[pair.Defender].VelocityMetersPerSecond);
            Vector2 toward = Planar(world.Players[pair.Defender].PositionMeters) - Planar(world.Players[pair.Receiver].PositionMeters);
            float distance = toward.Length();
            if (distance < 0.05f)
            {
                continue;
            }

            toward /= distance;
            float grip = state.Holding ? 0.62f : Math.Clamp(0.5f + 1.25f * state.Margin, 0.06f, 0.96f);
            float into = MathF.Max(0f, Vector2.Dot(his - own, toward));
            const float bite = 0.3f;
            his -= toward * (into * grip * bite);
            own += toward * (into * (1f - grip) * bite * Math.Clamp(_physicals[pair.Receiver].MassKilograms / _physicals[pair.Defender].MassKilograms, 0.6f, 1.6f));
            if (state.Holding)
            {
                // He is being pulled back by a man behind him.
                his -= toward * MathF.Min(0f, Vector2.Dot(his - own, toward)) * 0.12f;
            }
            else if (state.Margin > 0f)
            {
                his.Y -= pair.Side * attackSign * MathF.Min(state.Margin, 0.4f) * 11f * dt;
            }

            players[pair.Receiver] = Moved(world.Players[pair.Receiver], players[pair.Receiver], his, dt);
            players[pair.Defender] = Moved(world.Players[pair.Defender], players[pair.Defender], own, dt);
        }
    }

    private static PlayerSnapshot Moved(PlayerSnapshot before, PlayerSnapshot proposed, Vector2 velocity, float dt) => new(
        proposed.EntityId, proposed.PlayerId, proposed.TeamId,
        proposed.PositionMeters + (new Vector3(velocity, 0f) - proposed.VelocityMetersPerSecond) * dt, new Vector3(velocity, 0f), proposed.HeadingRadians);

    /// <summary>True for a defender the contest still belongs to; the coverage plan does not order contact for him.</summary>
    internal bool Busy(ImmutableArray<PressState> states, int slot)
    {
        for (int i = 0; i < _pairs.Length; i++)
        {
            if (_pairs[i].Defender == slot || _pairs[i].Receiver == slot)
            {
                return states[i].Phase != PressPhase.Done;
            }
        }

        return false;
    }

    internal bool Presses(int slot) => Array.Exists(_pairs, pair => pair.Defender == slot || pair.Receiver == slot);

    internal IReadOnlyList<PressSnapshot> Project(ImmutableArray<PressState> states)
    {
        if (_rows is not null && _published == states)
        {
            return _rows;
        }

        var rows = new PressSnapshot[_pairs.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            Pair pair = _pairs[i];
            PressState state = states[i];
            rows[i] = new PressSnapshot(_players[pair.Defender], _players[pair.Receiver], pair.Technique, pair.Leverage, state.Phase,
                new SimulationTick(state.Since), pair.Footwork, state.Hands, state.Jam, state.Outcome, pair.Side, new SimulationTick(state.Contact))
            { Holding = state.Holding };
        }

        (_published, _rows) = (states, rows);
        return rows;
    }

    internal static byte[] Encode(ImmutableArray<PressState> states)
    {
        using var bytes = new MemoryStream(states.Length * 32);
        using var writer = new BinaryWriter(bytes);
        foreach (PressState state in states)
        {
            writer.Write((byte)state.Phase);
            writer.Write(state.Since);
            writer.Write(state.Contact);
            writer.Write((byte)state.Jam);
            writer.Write((byte)state.Hands);
            writer.Write((byte)state.Outcome);
            writer.Write(state.Margin);
            writer.Write(state.Until);
            writer.Write(state.Replaced);
            writer.Write(state.Holding);
        }

        writer.Flush();
        return bytes.ToArray();
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    // A stream of its own: the outcome stream of the play stays where it is.
    private static SplitMix64 Roll(ulong seed, int slot, int salt) => new(seed ^ 0x7C3A5D19E2B4F061UL ^ ((ulong)slot << 40) ^ ((ulong)salt << 48));

    private static float Unit(ref SplitMix64 random) => (float)random.NextUnitInterval();
}

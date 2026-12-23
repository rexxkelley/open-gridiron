// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Teams;

/// <summary>The four original M6 team identities, each with a distinct scheme and roster bias.</summary>
public enum TeamArchetype
{
    PowerRun,
    WestCoast,
    AirRaid,
    Lockdown
}

/// <summary>
/// Deterministic fictional roster generator. The same archetype and seed always produce the same
/// <see cref="TeamDefinition"/>; the checked-in M6 teams are the canonical seed-<see cref="CanonicalSeed"/>
/// output. Generation uses only <see cref="SplitMix64"/> and bounded arithmetic, with no clock, I/O or
/// ambient randomness.
/// </summary>
public static class RosterGenerator
{
    /// <summary>Seed used to generate the four checked-in exhibition teams.</summary>
    public const ulong CanonicalSeed = 2026UL;

    private static readonly RolePlan[] RolePlans =
    [
        new(PositionRole.Quarterback, [7, 12], ["field-general", "pocket-commander"]),
        new(PositionRole.RunningBack, [22, 28, 34], ["one-cut-back", "power-back", "third-down-back"]),
        new(
            PositionRole.Receiver,
            [80, 81, 83, 85, 87, 89],
            ["split-end", "flanker", "slot-receiver", "deep-threat", "possession-receiver", "kick-specialist"]),
        new(PositionRole.TightEnd, [44, 47], ["inline-tight-end", "move-tight-end"]),
        new(PositionRole.Center, [55, 61], ["anchor-center", "zone-center"]),
        new(PositionRole.Guard, [62, 66, 70, 74], ["power-guard", "pull-guard", "zone-guard", "swing-guard"]),
        new(
            PositionRole.Tackle,
            [71, 75, 76, 79],
            ["blindside-tackle", "right-tackle", "swing-tackle", "developmental-tackle"]),
        new(PositionRole.End, [90, 91, 95, 97], ["speed-rusher", "power-end", "edge-setter", "rotational-end"]),
        new(
            PositionRole.DefensiveTackle,
            [92, 93, 94, 98],
            ["nose-tackle", "three-technique", "run-stuffer", "rotational-tackle"]),
        new(
            PositionRole.Linebacker,
            [41, 45, 50, 52, 54, 56],
            ["mike-linebacker", "will-linebacker", "sam-linebacker", "blitz-linebacker", "coverage-linebacker", "core-linebacker"]),
        new(
            PositionRole.Cornerback,
            [21, 23, 24, 26, 29],
            ["shutdown-corner", "field-corner", "boundary-corner", "nickel-corner", "dime-corner"]),
        new(PositionRole.Safety, [30, 31, 32, 35], ["free-safety", "strong-safety", "box-safety", "punt-specialist"])
    ];

    private static readonly string[] FirstNames =
    [
        "Alaric", "Ansel", "Arden", "Beckett", "Bram", "Calder", "Cassian", "Corin", "Dain", "Dorian",
        "Elias", "Emrys", "Fenwick", "Fenn", "Gideon", "Greer", "Halden", "Hollis", "Ivo", "Jarek",
        "Joss", "Keir", "Kellan", "Larkin", "Lior", "Lorcan", "Marek", "Miro", "Nels", "Niko",
        "Orrin", "Oren", "Penn", "Pike", "Quinlan", "Reid", "Rhys", "Rowan", "Silas", "Soren",
        "Tavis", "Thane", "Ulric", "Viggo", "Wren", "Xander", "Yarrow", "Zane", "Brannoc", "Cael",
        "Devrin", "Ewan", "Garrick", "Iser", "Kieran", "Lucan", "Merrick", "Ozias", "Rooke", "Torin",
        "Avery", "Briar", "Cato", "Dresden"
    ];

    private static readonly string[] LastNames =
    [
        "Ashford", "Alder", "Blackwood", "Brant", "Calloway", "Corbin", "Drakeford", "Dunmore", "Ellery", "Everly",
        "Fairmont", "Frost", "Galloway", "Greaves", "Harker", "Harlan", "Ironwood", "Ives", "Jarrett", "Jessup",
        "Kelso", "Kestrel", "Larkspur", "Lindholm", "Merrow", "Moss", "Naylor", "Northcott", "Oakley", "Orrick",
        "Pell", "Pryce", "Quarrier", "Redfern", "Rook", "Sable", "Stonebridge", "Tallow", "Thorne", "Umber",
        "Vale", "Vance", "Whitlock", "Wilder", "Wyck", "Yardley", "Yarrow", "Zorich", "Brann", "Corwin",
        "Denholm", "Easton", "Fallow", "Grimshaw", "Halstead", "Kincaid", "Lorne", "Marrow", "Norwood", "Ostry",
        "Pemberton", "Quill", "Ravensworth", "Sorenson"
    ];

    /// <summary>Generates the canonical team for an archetype and seed.</summary>
    public static TeamDefinition Generate(TeamArchetype archetype, ulong seed)
    {
        if (!Enum.IsDefined(archetype))
        {
            throw new ArgumentOutOfRangeException(nameof(archetype));
        }

        ArchetypeProfile profile = ProfileFor(archetype);
        ulong streamSeed = seed ^ (((ulong)archetype + 1UL) * 0x9E3779B97F4A7C15UL);
        var random = new SplitMix64(streamSeed);
        int nameBlockBase = (int)archetype * 1024;
        var players = ImmutableArray.CreateBuilder<RosterPlayerDefinition>(TeamValidator.RequiredRosterSize);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedAttributes = new HashSet<AttributeSignature>();
        int playerNumber = 0;
        foreach (RolePlan plan in RolePlans)
        {
            for (int depth = 1; depth <= plan.Jerseys.Length; depth++)
            {
                playerNumber++;
                players.Add(GeneratePlayer(
                    archetype,
                    plan,
                    depth,
                    profile.PlayerIdBase + playerNumber,
                    nameBlockBase,
                    ref random,
                    usedNames,
                    usedAttributes));
            }
        }

        return new TeamDefinition(
            profile.Id,
            1,
            profile.City,
            profile.Name,
            profile.Abbreviation,
            profile.PrimaryColorHex,
            profile.SecondaryColorHex,
            profile.AccentColorHex,
            profile.LogoAssetPath,
            profile.Tendencies,
            players.MoveToImmutable());
    }

    private static RosterPlayerDefinition GeneratePlayer(
        TeamArchetype archetype,
        RolePlan plan,
        int depth,
        int playerId,
        int nameBlockBase,
        ref SplitMix64 random,
        HashSet<string> usedNames,
        HashSet<AttributeSignature> usedAttributes)
    {
        string positionalArchetype = plan.Archetypes[depth - 1];
        for (int attempt = 0; attempt < 8; attempt++)
        {
            DraftAttributes draft = DraftAttributesFor(
                archetype, plan.Role, depth, positionalArchetype, ref random);
            var signature = new AttributeSignature(
                draft.Physical, draft.Contact, draft.Catch, draft.Quarterback, draft.Intelligence, draft.Kicker);
            if (!usedAttributes.Add(signature))
            {
                continue;
            }

            string name = NextUniqueName(ref random, usedNames, nameBlockBase);
            return new RosterPlayerDefinition(
                new PlayerId(playerId),
                name,
                plan.Jerseys[depth - 1],
                plan.Role,
                positionalArchetype,
                draft.Physical,
                draft.Contact,
                draft.Catch,
                draft.Quarterback,
                draft.Intelligence,
                depth,
                draft.Kicker)
            {
                // One left-handed quarterback and two left-footed kickers in the league.
                LeftHanded = (archetype, plan.Role, depth) is (TeamArchetype.Lockdown, PositionRole.Quarterback, 1),
                LeftFooted = (archetype, plan.Role, depth) is (TeamArchetype.WestCoast, PositionRole.Receiver, 6) or
                    (TeamArchetype.AirRaid, PositionRole.Safety, 4)
            };
        }

        throw new InvalidOperationException(
            $"RosterGenerator: could not produce a unique {plan.Role} attribute profile.");
    }

    private static DraftAttributes DraftAttributesFor(
        TeamArchetype archetype,
        PositionRole role,
        int depth,
        string positionalArchetype,
        ref SplitMix64 random)
    {
        RoleBaseline baseline = BaselineFor(role);
        Bias bias = BiasFor(archetype, role);
        PhysicalBase physical = baseline.Physical;
        float physicalStarter = 1f + ((4 - Math.Min(depth, 4)) * 0.005f);
        float starterBonus = MathF.Max(0f, 0.02f - (depth * 0.006f));

        float speed = Math.Clamp(
            (physical.Speed * (1f + bias.Speed) * physicalStarter) + Jitter(ref random, 0.04f), 3.6f, 8.9f);
        float sprint = Math.Clamp(
            (physical.Sprint * (1f + bias.Speed) * physicalStarter) + Jitter(ref random, 0.06f),
            speed + 0.25f,
            10.4f);
        var playerPhysical = new PlayerPhysicalProperties(
            Round3(Math.Clamp((physical.Mass * (1f + bias.Mass)) + Jitter(ref random, 1.2f), 60f, 180f)),
            Round3(speed),
            Round3(sprint),
            Round3(Math.Clamp(
                (physical.Acceleration * (1f + bias.Acceleration) * physicalStarter) + Jitter(ref random, 0.08f),
                2.1f,
                11.5f)),
            Round3(Math.Clamp((physical.Braking * physicalStarter) + Jitter(ref random, 0.1f), 2.1f, 11.5f)),
            Round3(Math.Clamp(physical.Turn + Jitter(ref random, 0.08f), 2.1f, 11.5f)),
            Round3(Math.Clamp(physical.Height + Jitter(ref random, 0.018f), 1.62f, 2.08f)),
            Round3(Math.Clamp(physical.Traction + Jitter(ref random, 0.012f), 0.9f, 1.1f)));

        ContactBase contact = baseline.Contact;
        var playerContact = new ContactAttributes(
            Strength: Norm(contact.Strength + bias.Strength + starterBonus + Jitter(ref random, 0.015f)),
            TackleTechnique: Norm(contact.Tackle + bias.Tackle + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            BlockTechnique: Norm(contact.Block + bias.Block + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            ShedTechnique: Norm(contact.Shed + bias.Shed + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            Balance: Norm(contact.Balance + bias.Balance + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            ContactStability: Norm(contact.Stability + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            TackleReachMeters: Round3(Math.Clamp(contact.Reach + Jitter(ref random, 0.01f), 0.6f, 1.6f)),
            Grip: Norm(contact.Grip + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            Anticipation: Norm(contact.Anticipation + bias.Awareness + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            BallSecurity: Norm(contact.BallSecurity + bias.BallSecurity + Jitter(ref random, 0.01f)),
            MomentumRetention: Norm(contact.Momentum + bias.Momentum + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            CollisionRadiusMeters: Round3(Math.Clamp(contact.Radius + Jitter(ref random, 0.006f), 0.2f, 0.6f)));

        CatchBase catchBase = baseline.Catch;
        var playerCatch = new CatchAttributes(
            Hands: Norm(catchBase.Hands + bias.CatchHands + starterBonus + Jitter(ref random, 0.012f)),
            ReachMeters: Round3(Math.Clamp(catchBase.Reach + bias.CatchReach + Jitter(ref random, 0.008f), 0.6f, 1.15f)),
            Tracking: Norm(catchBase.Tracking + bias.CatchTracking + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)));

        QuarterbackBase quarterback = baseline.Quarterback;
        var playerQuarterback = new QuarterbackAttributes(
            MaximumThrowMetersPerSecond: Round3(Math.Clamp(
                quarterback.Throw + bias.Throw + Jitter(ref random, 0.5f), 16f, 41.5f)),
            Accuracy: Norm(quarterback.Accuracy + bias.Accuracy + starterBonus + Jitter(ref random, 0.01f)),
            ReleaseSpeed: Norm(quarterback.Release + bias.Release + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            Footwork: Norm(quarterback.Footwork + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            Mechanics: Norm(quarterback.Mechanics + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            MovingAccuracy: Norm(quarterback.MovingAccuracy + (bias.Accuracy * 0.5f) + Jitter(ref random, 0.012f)),
            MovingStrength: Norm(quarterback.MovingStrength + Jitter(ref random, 0.012f)),
            OrientationSensitivity: Norm(quarterback.Orientation + Jitter(ref random, 0.012f)),
            Anticipation: Norm(quarterback.Anticipation + bias.Anticipation + Jitter(ref random, 0.012f)));

        IntelligenceBase intelligence = baseline.Intelligence;
        var playerIntelligence = new PlayerIntelligenceProfile(
            Awareness: Norm(intelligence.Awareness + bias.Awareness + starterBonus + Jitter(ref random, 0.012f)),
            ReactionSpeed: Norm(intelligence.Reaction + bias.Reaction + (starterBonus * 0.5f) + Jitter(ref random, 0.012f)),
            RiskTolerance: Norm(intelligence.Risk + bias.Risk + Jitter(ref random, 0.014f)),
            Vision: Norm(intelligence.Vision + bias.Vision + starterBonus + Jitter(ref random, 0.012f)),
            TechniqueDiscipline: Norm(
                intelligence.Discipline + bias.Discipline + starterBonus + Jitter(ref random, 0.01f)));

        KickerAttributes? kicker = positionalArchetype switch
        {
            "kick-specialist" => DraftKicker(archetype, punter: false, ref random),
            "punt-specialist" => DraftKicker(archetype, punter: true, ref random),
            _ => null
        };

        return new DraftAttributes(playerPhysical, playerContact, playerCatch, playerQuarterback, playerIntelligence, kicker);
    }

    private static KickerAttributes DraftKicker(
        TeamArchetype archetype, bool punter, ref SplitMix64 random)
    {
        float legStrength = punter ? 0.90f : 0.80f;
        float accuracy = punter ? 0.70f : 0.88f;
        float technique = 0.84f;
        float consistency = punter ? 0.80f : 0.86f;
        switch (archetype)
        {
            case TeamArchetype.PowerRun:
                if (punter)
                {
                    consistency += 0.01f;
                }
                else
                {
                    accuracy += 0.02f;
                    consistency += 0.01f;
                }

                break;
            case TeamArchetype.WestCoast:
                if (punter)
                {
                    technique += 0.03f;
                    consistency += 0.05f;
                }
                else
                {
                    accuracy += 0.06f;
                    technique += 0.03f;
                    consistency += 0.05f;
                }

                break;
            case TeamArchetype.AirRaid:
                legStrength += 0.03f;
                if (!punter)
                {
                    accuracy += 0.01f;
                }

                break;
            case TeamArchetype.Lockdown:
                if (punter)
                {
                    legStrength += 0.02f;
                    technique += 0.02f;
                }
                else
                {
                    accuracy += 0.03f;
                    consistency += 0.03f;
                }

                break;
            default:
                break;
        }

        return new KickerAttributes(
            Norm(legStrength + Jitter(ref random, 0.012f)),
            Norm(accuracy + Jitter(ref random, 0.012f)),
            Norm(technique + Jitter(ref random, 0.012f)),
            Norm(consistency + Jitter(ref random, 0.012f)));
    }

    private static string NextUniqueName(ref SplitMix64 random, HashSet<string> usedNames, int nameBlockBase)
    {
        for (int attempt = 0; attempt < 512; attempt++)
        {
            int index = nameBlockBase + (int)(random.Next(DrawSite.RosterGeneration, -1) % 1024UL);
            string first = FirstNames[index % 64];
            string last = LastNames[(index / 64) % 64];
            string name = first + " " + last;
            if (usedNames.Add(name))
            {
                return name;
            }
        }

        throw new InvalidOperationException("RosterGenerator: exhausted the fictional name pool.");
    }

    private static ArchetypeProfile ProfileFor(TeamArchetype archetype) => archetype switch
    {
        TeamArchetype.PowerRun => new ArchetypeProfile(
            "ironworks-forge", "Ironworks", "Forge", "FOR", "#2f4f6f", "#d96b27", "#f0c419",
            "content/assets/export/logos/ironworks-forge.svg",
            new CoachingTendencies(0.42f, 0.62f, 0.44f, 0.38f, 0.48f, 0.16f), 1000),
        TeamArchetype.WestCoast => new ArchetypeProfile(
            "cascadia-timber", "Cascadia", "Timber", "CAS", "#1f5c3a", "#d8e2dc", "#e09f3e",
            "content/assets/export/logos/cascadia-timber.svg",
            new CoachingTendencies(0.55f, 0.50f, 0.24f, 0.46f, 0.32f, 0.20f), 2000),
        TeamArchetype.AirRaid => new ArchetypeProfile(
            "sunbelt-zephyrs", "Sunbelt", "Zephyrs", "ZEP", "#6d28d9", "#f59e0b", "#38bdf8",
            "content/assets/export/logos/sunbelt-zephyrs.svg",
            new CoachingTendencies(0.70f, 0.64f, 0.28f, 0.78f, 0.42f, 0.42f), 3000),
        TeamArchetype.Lockdown => new ArchetypeProfile(
            "harbor-sentinels", "Harbor", "Sentinels", "SEN", "#0f3460", "#94a3b8", "#22d3ee",
            "content/assets/export/logos/harbor-sentinels.svg",
            new CoachingTendencies(0.46f, 0.38f, 0.30f, 0.34f, 0.24f, 0.14f), 4000),
        _ => throw new ArgumentOutOfRangeException(nameof(archetype))
    };

    private static Bias BiasFor(TeamArchetype archetype, PositionRole role) => archetype switch
    {
        TeamArchetype.PowerRun => role switch
        {
            PositionRole.Quarterback => new Bias(Throw: -0.5f, Accuracy: 0.01f, Awareness: 0.02f),
            PositionRole.RunningBack => new Bias(
                Mass: 0.05f, Speed: -0.01f, Strength: 0.05f, Balance: 0.02f, BallSecurity: 0.02f, Momentum: 0.04f),
            PositionRole.Receiver => new Bias(Speed: -0.015f, Acceleration: -0.01f, CatchHands: -0.01f),
            PositionRole.TightEnd => new Bias(Mass: 0.03f, Strength: 0.03f, Block: 0.04f),
            PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => new Bias(
                Mass: 0.08f, Speed: -0.02f, Acceleration: -0.02f, Strength: 0.03f, Block: 0.04f,
                Momentum: 0.03f, Discipline: 0.02f),
            PositionRole.End => new Bias(Mass: 0.02f, Speed: -0.01f, Strength: 0.04f, Shed: 0.03f),
            PositionRole.DefensiveTackle => new Bias(Mass: 0.03f, Speed: -0.01f, Strength: 0.04f, Shed: 0.03f),
            PositionRole.Linebacker => new Bias(Strength: 0.03f, Shed: 0.02f, Tackle: 0.02f),
            PositionRole.Cornerback or PositionRole.Safety => new Bias(Speed: -0.01f, Tackle: 0.02f),
            _ => default
        },
        TeamArchetype.WestCoast => role switch
        {
            PositionRole.Quarterback => new Bias(
                Accuracy: 0.05f, Anticipation: 0.04f, Awareness: 0.03f, Vision: 0.03f, Discipline: 0.02f),
            PositionRole.RunningBack => new Bias(CatchHands: 0.03f, CatchTracking: 0.02f, Block: 0.03f),
            PositionRole.Receiver => new Bias(
                Speed: -0.005f, CatchHands: 0.03f, CatchTracking: 0.03f, Discipline: 0.02f),
            PositionRole.TightEnd => new Bias(CatchHands: 0.03f, Block: 0.02f),
            PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => new Bias(
                Mass: 0.01f, Block: 0.03f, Discipline: 0.03f),
            PositionRole.End => new Bias(Awareness: 0.02f, Shed: 0.01f, Discipline: 0.02f),
            PositionRole.DefensiveTackle => new Bias(Awareness: 0.02f, Discipline: 0.02f),
            PositionRole.Linebacker => new Bias(Awareness: 0.03f, Tackle: 0.02f, Discipline: 0.03f),
            PositionRole.Cornerback => new Bias(
                CatchHands: 0.01f, CatchTracking: 0.02f, Awareness: 0.04f, Anticipation: 0.04f, Discipline: 0.05f),
            PositionRole.Safety => new Bias(
                CatchHands: 0.01f, CatchTracking: 0.02f, Awareness: 0.04f, Anticipation: 0.04f, Discipline: 0.05f),
            _ => default
        },
        TeamArchetype.AirRaid => role switch
        {
            PositionRole.Quarterback => new Bias(
                Throw: 4.5f, Accuracy: 0.02f, Release: 0.04f, Awareness: 0.01f),
            PositionRole.RunningBack => new Bias(Mass: -0.03f, Speed: 0.02f, CatchHands: 0.02f),
            PositionRole.Receiver => new Bias(
                Mass: -0.04f, Speed: 0.04f, Acceleration: 0.04f, CatchHands: 0.02f,
                CatchTracking: 0.02f, CatchReach: 0.01f),
            PositionRole.TightEnd => new Bias(Mass: -0.03f, Speed: 0.02f, CatchHands: 0.02f),
            PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => new Bias(
                Mass: -0.04f, Speed: 0.025f, Acceleration: 0.02f, Block: -0.01f),
            PositionRole.End => new Bias(Mass: -0.03f, Speed: 0.03f, Strength: -0.02f, Shed: 0.02f),
            PositionRole.DefensiveTackle => new Bias(Mass: -0.04f, Speed: 0.03f, Strength: -0.02f),
            PositionRole.Linebacker => new Bias(
                Speed: 0.03f, Strength: -0.03f, Tackle: 0.02f, CatchHands: 0.03f),
            PositionRole.Cornerback => new Bias(
                Speed: 0.04f, Acceleration: 0.03f, Tackle: -0.02f, CatchHands: 0.08f,
                CatchTracking: 0.05f, Anticipation: 0.03f),
            PositionRole.Safety => new Bias(
                Speed: 0.03f, CatchHands: 0.06f, CatchTracking: 0.04f, Anticipation: 0.02f),
            _ => default
        },
        TeamArchetype.Lockdown => role switch
        {
            PositionRole.Quarterback => new Bias(
                Accuracy: 0.03f, Awareness: 0.02f, Risk: -0.08f, Vision: 0.02f),
            PositionRole.RunningBack => new Bias(
                Speed: -0.01f, Balance: 0.03f, BallSecurity: 0.05f, Momentum: 0.03f, Risk: -0.04f),
            PositionRole.Receiver => new Bias(
                Speed: -0.01f, CatchHands: 0.02f, CatchTracking: 0.02f, Discipline: 0.02f),
            PositionRole.TightEnd => new Bias(CatchHands: 0.01f, Block: 0.03f, Discipline: 0.02f),
            PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => new Bias(
                Mass: 0.01f, Block: 0.03f, Discipline: 0.03f),
            PositionRole.End => new Bias(
                Strength: 0.03f, Tackle: 0.02f, Shed: 0.03f, Awareness: 0.03f, Discipline: 0.03f),
            PositionRole.DefensiveTackle => new Bias(
                Strength: 0.03f, Tackle: 0.02f, Shed: 0.03f, Awareness: 0.03f, Discipline: 0.03f),
            PositionRole.Linebacker => new Bias(
                Strength: 0.02f, Tackle: 0.05f, Shed: 0.04f, Anticipation: 0.03f, Awareness: 0.04f,
                Discipline: 0.06f),
            PositionRole.Cornerback => new Bias(
                Strength: 0.02f, Tackle: 0.04f, CatchHands: 0.04f, Awareness: 0.05f,
                Anticipation: 0.06f, Discipline: 0.07f),
            PositionRole.Safety => new Bias(
                Tackle: 0.05f, CatchHands: 0.04f, Awareness: 0.05f, Anticipation: 0.04f, Discipline: 0.07f),
            _ => default
        },
        _ => default
    };

    private static RoleBaseline BaselineFor(PositionRole role) => role switch
    {
        PositionRole.Quarterback => new RoleBaseline(
            new PhysicalBase(101f, 1.91f, 6.0f, 8.1f, 5.4f, 6.8f, 6.7f, 1.00f),
            new ContactBase(0.56f, 0.45f, 0.46f, 0.38f, 0.74f, 0.70f, 1.02f, 0.50f, 0.68f, 0.88f, 0.60f, 0.36f),
            new CatchBase(0.62f, 0.87f, 0.70f),
            new QuarterbackBase(31f, 0.83f, 0.78f, 0.80f, 0.82f, 0.68f, 0.80f, 0.52f, 0.86f),
            new IntelligenceBase(0.82f, 0.80f, 0.48f, 0.84f, 0.84f)),
        PositionRole.RunningBack => new RoleBaseline(
            new PhysicalBase(96f, 1.78f, 6.5f, 9.0f, 7.0f, 8.5f, 8.2f, 1.08f),
            new ContactBase(0.78f, 0.52f, 0.68f, 0.50f, 0.82f, 0.80f, 1.02f, 0.58f, 0.62f, 0.90f, 0.82f, 0.36f),
            new CatchBase(0.78f, 0.90f, 0.80f),
            new QuarterbackBase(22f, 0.34f, 0.38f, 0.42f, 0.36f, 0.28f, 0.38f, 0.30f, 0.30f),
            new IntelligenceBase(0.78f, 0.80f, 0.56f, 0.82f, 0.78f)),
        PositionRole.Fullback => new RoleBaseline(
            new PhysicalBase(112f, 1.85f, 5.8f, 7.6f, 6.0f, 7.6f, 6.8f, 1.04f),
            new ContactBase(0.84f, 0.55f, 0.78f, 0.55f, 0.80f, 0.82f, 1.02f, 0.60f, 0.62f, 0.90f, 0.84f, 0.38f),
            new CatchBase(0.72f, 0.88f, 0.74f),
            new QuarterbackBase(21f, 0.30f, 0.34f, 0.38f, 0.32f, 0.24f, 0.34f, 0.28f, 0.28f),
            new IntelligenceBase(0.76f, 0.76f, 0.50f, 0.78f, 0.80f)),
        PositionRole.Receiver => new RoleBaseline(
            new PhysicalBase(86f, 1.86f, 6.8f, 9.5f, 6.2f, 7.5f, 7.2f, 1.06f),
            new ContactBase(0.58f, 0.48f, 0.56f, 0.42f, 0.80f, 0.76f, 1.05f, 0.54f, 0.66f, 0.84f, 0.74f, 0.34f),
            new CatchBase(0.88f, 0.97f, 0.90f),
            new QuarterbackBase(24f, 0.32f, 0.42f, 0.46f, 0.40f, 0.30f, 0.42f, 0.32f, 0.34f),
            new IntelligenceBase(0.80f, 0.84f, 0.55f, 0.82f, 0.82f)),
        PositionRole.TightEnd => new RoleBaseline(
            new PhysicalBase(114f, 1.96f, 6.2f, 8.45f, 5.6f, 7.0f, 6.4f, 1.02f),
            new ContactBase(0.82f, 0.58f, 0.84f, 0.56f, 0.80f, 0.82f, 1.04f, 0.62f, 0.66f, 0.86f, 0.80f, 0.38f),
            new CatchBase(0.84f, 0.97f, 0.86f),
            new QuarterbackBase(23f, 0.33f, 0.38f, 0.42f, 0.36f, 0.28f, 0.38f, 0.30f, 0.30f),
            new IntelligenceBase(0.78f, 0.76f, 0.45f, 0.78f, 0.82f)),
        PositionRole.Center => new RoleBaseline(
            new PhysicalBase(146f, 1.96f, 4.8f, 6.35f, 4.0f, 5.8f, 4.8f, 0.94f),
            new ContactBase(0.92f, 0.55f, 0.94f, 0.55f, 0.82f, 0.88f, 1.02f, 0.58f, 0.60f, 0.80f, 0.86f, 0.40f),
            new CatchBase(0.10f, 0.78f, 0.52f),
            new QuarterbackBase(20f, 0.22f, 0.25f, 0.28f, 0.22f, 0.18f, 0.24f, 0.22f, 0.20f),
            new IntelligenceBase(0.78f, 0.74f, 0.32f, 0.72f, 0.86f)),
        PositionRole.Guard => new RoleBaseline(
            new PhysicalBase(147f, 1.96f, 4.9f, 6.45f, 4.2f, 6.0f, 5.0f, 0.94f),
            new ContactBase(0.93f, 0.55f, 0.94f, 0.56f, 0.82f, 0.88f, 1.02f, 0.58f, 0.60f, 0.80f, 0.87f, 0.40f),
            new CatchBase(0.10f, 0.78f, 0.52f),
            new QuarterbackBase(20f, 0.22f, 0.25f, 0.28f, 0.22f, 0.18f, 0.24f, 0.22f, 0.20f),
            new IntelligenceBase(0.78f, 0.74f, 0.32f, 0.72f, 0.86f)),
        PositionRole.Tackle => new RoleBaseline(
            new PhysicalBase(145f, 1.97f, 5.0f, 6.55f, 4.3f, 6.1f, 5.1f, 0.94f),
            new ContactBase(0.92f, 0.54f, 0.95f, 0.55f, 0.82f, 0.88f, 1.02f, 0.58f, 0.60f, 0.80f, 0.86f, 0.40f),
            new CatchBase(0.10f, 0.78f, 0.52f),
            new QuarterbackBase(20f, 0.22f, 0.25f, 0.28f, 0.22f, 0.18f, 0.24f, 0.22f, 0.20f),
            new IntelligenceBase(0.78f, 0.74f, 0.32f, 0.72f, 0.86f)),
        PositionRole.End => new RoleBaseline(
            new PhysicalBase(118f, 1.93f, 6.2f, 8.45f, 6.1f, 7.2f, 6.9f, 1.04f),
            new ContactBase(0.88f, 0.78f, 0.68f, 0.82f, 0.78f, 0.82f, 1.10f, 0.70f, 0.72f, 0.76f, 0.80f, 0.38f),
            new CatchBase(0.10f, 0.78f, 0.52f),
            new QuarterbackBase(21f, 0.24f, 0.28f, 0.30f, 0.24f, 0.20f, 0.26f, 0.24f, 0.22f),
            new IntelligenceBase(0.78f, 0.80f, 0.55f, 0.74f, 0.80f)),
        PositionRole.DefensiveTackle => new RoleBaseline(
            new PhysicalBase(138f, 1.93f, 5.2f, 7.1f, 4.8f, 6.4f, 5.4f, 1.00f),
            new ContactBase(0.92f, 0.80f, 0.66f, 0.86f, 0.78f, 0.86f, 1.06f, 0.72f, 0.70f, 0.74f, 0.84f, 0.40f),
            new CatchBase(0.08f, 0.76f, 0.48f),
            new QuarterbackBase(20f, 0.20f, 0.24f, 0.26f, 0.20f, 0.16f, 0.22f, 0.20f, 0.18f),
            new IntelligenceBase(0.76f, 0.74f, 0.50f, 0.72f, 0.80f)),
        PositionRole.Linebacker => new RoleBaseline(
            new PhysicalBase(111f, 1.88f, 6.2f, 8.4f, 5.9f, 7.5f, 7.1f, 1.04f),
            new ContactBase(0.86f, 0.88f, 0.70f, 0.84f, 0.80f, 0.84f, 1.08f, 0.78f, 0.78f, 0.78f, 0.82f, 0.38f),
            new CatchBase(0.12f, 0.86f, 0.68f),
            new QuarterbackBase(22f, 0.28f, 0.32f, 0.34f, 0.28f, 0.22f, 0.30f, 0.26f, 0.26f),
            new IntelligenceBase(0.82f, 0.80f, 0.50f, 0.80f, 0.84f)),
        PositionRole.Cornerback => new RoleBaseline(
            new PhysicalBase(88f, 1.83f, 6.9f, 9.45f, 6.5f, 8.2f, 8.0f, 1.06f),
            new ContactBase(0.62f, 0.80f, 0.52f, 0.68f, 0.86f, 0.78f, 1.06f, 0.66f, 0.84f, 0.80f, 0.72f, 0.34f),
            new CatchBase(0.18f, 0.92f, 0.82f),
            new QuarterbackBase(23f, 0.30f, 0.36f, 0.38f, 0.32f, 0.26f, 0.34f, 0.28f, 0.30f),
            new IntelligenceBase(0.84f, 0.84f, 0.55f, 0.82f, 0.86f)),
        PositionRole.Safety => new RoleBaseline(
            new PhysicalBase(95f, 1.86f, 6.7f, 9.15f, 6.2f, 7.8f, 7.5f, 1.04f),
            new ContactBase(0.74f, 0.88f, 0.58f, 0.76f, 0.84f, 0.82f, 1.08f, 0.72f, 0.82f, 0.80f, 0.78f, 0.36f),
            new CatchBase(0.20f, 0.94f, 0.84f),
            new QuarterbackBase(22f, 0.30f, 0.34f, 0.36f, 0.30f, 0.24f, 0.32f, 0.26f, 0.28f),
            new IntelligenceBase(0.86f, 0.82f, 0.45f, 0.84f, 0.88f)),
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static float Jitter(ref SplitMix64 random, float amplitude) =>
        (((float)random.NextUnitInterval(DrawSite.RosterGeneration, -1) * 2f) - 1f) * amplitude;

    private static float Norm(float value) => Round3(Math.Clamp(value, 0f, 1f));

    private static float Round3(float value) => MathF.Round(value, 3, MidpointRounding.AwayFromZero);

    private readonly record struct RolePlan(PositionRole Role, int[] Jerseys, string[] Archetypes);

    private readonly record struct ArchetypeProfile(
        string Id,
        string City,
        string Name,
        string Abbreviation,
        string PrimaryColorHex,
        string SecondaryColorHex,
        string AccentColorHex,
        string LogoAssetPath,
        CoachingTendencies Tendencies,
        int PlayerIdBase);

    private readonly record struct RoleBaseline(
        PhysicalBase Physical,
        ContactBase Contact,
        CatchBase Catch,
        QuarterbackBase Quarterback,
        IntelligenceBase Intelligence);

    private readonly record struct PhysicalBase(
        float Mass, float Height, float Speed, float Sprint, float Acceleration, float Braking,
        float Turn, float Traction);

    private readonly record struct ContactBase(
        float Strength, float Tackle, float Block, float Shed, float Balance, float Stability,
        float Reach, float Grip, float Anticipation, float BallSecurity, float Momentum, float Radius);

    private readonly record struct CatchBase(float Hands, float Reach, float Tracking);

    private readonly record struct QuarterbackBase(
        float Throw, float Accuracy, float Release, float Footwork, float Mechanics,
        float MovingAccuracy, float MovingStrength, float Orientation, float Anticipation);

    private readonly record struct IntelligenceBase(
        float Awareness, float Reaction, float Risk, float Vision, float Discipline);

    private readonly record struct DraftAttributes(
        PlayerPhysicalProperties Physical,
        ContactAttributes Contact,
        CatchAttributes Catch,
        QuarterbackAttributes Quarterback,
        PlayerIntelligenceProfile Intelligence,
        KickerAttributes? Kicker);

    private readonly record struct AttributeSignature(
        PlayerPhysicalProperties Physical,
        ContactAttributes Contact,
        CatchAttributes Catch,
        QuarterbackAttributes Quarterback,
        PlayerIntelligenceProfile Intelligence,
        KickerAttributes? Kicker);

    private readonly record struct Bias(
        float Mass = 0f,
        float Speed = 0f,
        float Acceleration = 0f,
        float Strength = 0f,
        float Tackle = 0f,
        float Block = 0f,
        float Shed = 0f,
        float Balance = 0f,
        float Momentum = 0f,
        float BallSecurity = 0f,
        float CatchHands = 0f,
        float CatchTracking = 0f,
        float CatchReach = 0f,
        float Throw = 0f,
        float Accuracy = 0f,
        float Release = 0f,
        float Anticipation = 0f,
        float Awareness = 0f,
        float Reaction = 0f,
        float Risk = 0f,
        float Vision = 0f,
        float Discipline = 0f)
    {
    }
}

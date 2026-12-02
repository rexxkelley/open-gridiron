// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Contact;

/// <summary>Constructs the same offline contact repetition for the local client and headless drivers.</summary>
public static class ContactDrill
{
    public const string BackendId = "m3-contact-v1";

    public static PlayerId CarrierId { get; } = new(1);
    public static ControllerId CarrierController { get; } = new(1);
    public static ControllerId SecondController { get; } = new(2);
    public static ControllerId ThirdController { get; } = new(3);

    /// <summary>Resolves validated options with drill-specific defaults. The roster layout derives from these.</summary>
    public static ContactOptions Resolve(ContactOptions? options)
    {
        options ??= new ContactOptions();
        options.Validate();
        ValidateDrillBounds(options);
        return options with
        {
            Carrier = options.Carrier ?? DefaultCarrier(options.Drill),
            Defender = options.Defender ?? DefaultDefender(options.Drill),
            Blocker = options.Blocker ?? ContactProfiles.OffensiveLineman,
            Receiver = options.Receiver ?? ContactProfiles.WideReceiver,
            Catching = options.Catching ?? CatchAttributes.Reference
        };
    }

    private static void ValidateDrillBounds(ContactOptions options)
    {
        switch (options.Drill)
        {
            case ContactDrillKind.OpenFieldTackle when options.Defenders > 3:
                throw new ArgumentOutOfRangeException(nameof(options),
                    "The open-field drill accepts at most three defenders.");
            case ContactDrillKind.LineBattle when options.Blockers < 1:
                throw new ArgumentOutOfRangeException(nameof(options),
                    "The line battle requires at least one blocker.");
            case ContactDrillKind.LineBattle when options.Blockers + options.Defenders > 6:
                throw new ArgumentOutOfRangeException(nameof(options),
                    "The line battle accepts at most six linemen total.");
            case ContactDrillKind.ContestedPassing when options.Defenders > 3:
                throw new ArgumentOutOfRangeException(nameof(options),
                    "The contested-passing drill accepts at most three defenders.");
            case ContactDrillKind.CarrierContact when checked(options.Defenders + options.Blockers) > 21:
                throw new ArgumentOutOfRangeException(nameof(options),
                    "Carrier contact accepts at most 22 total participants.");
        }
    }

    /// <summary>Creates the authoritative runner for one contact practice repetition.</summary>
    public static MatchRunner Create(ContactOptions? options = null)
    {
        ContactOptions resolved = Resolve(options);
        var configuration = new SimulationConfiguration(1, 60, FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters);
        var metadata = new ReplayMetadata(ContractVersion.Current, new MatchId(31), configuration,
            new string('3', 64), MatchRunner.RulesId, BackendId, "m3-contact-practice",
            "m3-practice-local", MatchRunner.RandomAlgorithmId,
            new DeterministicSeeds(resolved.Seed, resolved.Seed ^ 0xA8539FUL, resolved.Seed ^ 0x1AEC2BUL));
        PlayerInitialization[] roster = BuildRoster(resolved);
        return new MatchRunner(metadata, roster, resolved);
    }

    /// <summary>Contact attributes of the slot's scripted or controlled participant at match start.</summary>
    internal static ContactAttributes AttributesFor(ContactOptions options, int slot)
    {
        if (slot == 0)
        {
            return options.Carrier!;
        }

        if (options.Drill == ContactDrillKind.ContestedPassing && slot == 1)
        {
            return options.Receiver!;
        }

        int maximumBlocker = MaximumBlockerSlot(options);
        if ((options.Drill is ContactDrillKind.LineBattle or ContactDrillKind.CarrierContact) &&
            slot <= maximumBlocker)
        {
            return options.Blocker!;
        }

        return options.Defender!;
    }

    internal static int MaximumBlockerSlot(ContactOptions options) => options.Drill switch
    {
        ContactDrillKind.LineBattle => options.Blockers,
        ContactDrillKind.CarrierContact => options.Blockers,
        _ => 0
    };

    private static ContactAttributes DefaultCarrier(ContactDrillKind drill) => drill switch
    {
        ContactDrillKind.LineBattle => ContactProfiles.Quarterback,
        ContactDrillKind.ContestedPassing => ContactProfiles.Quarterback,
        _ => ContactProfiles.RunningBack
    };

    private static ContactAttributes DefaultDefender(ContactDrillKind drill) => drill switch
    {
        ContactDrillKind.LineBattle => ContactProfiles.DefensiveLineman,
        _ => ContactProfiles.Linebacker
    };

    private static PlayerInitialization[] BuildRoster(ContactOptions options)
    {
        float angle = float.DegreesToRadians(options.ApproachAngleDegrees);
        return options.Drill switch
        {
            ContactDrillKind.OpenFieldTackle => BuildOpenFieldTackle(options, angle),
            ContactDrillKind.LineBattle => BuildLineBattle(options),
            ContactDrillKind.ContestedPassing => BuildContestedPassing(options, angle),
            _ => BuildCarrierContact(options, angle)
        };
    }

    private static PlayerInitialization[] BuildOpenFieldTackle(ContactOptions options, float angle)
    {
        // Construct the contact bearing: the carrier runs +X at the configured speed and meets the
        // defender at a common meeting point M. The defender starts on the ray at bearing `angle` from M,
        // already moving toward it, so the approach angle measured at contact is the cell's angle for any
        // carrier speed instead of degenerating into a foot race.
        const float meetingSeconds = 1.2f;
        var roster = new PlayerInitialization[options.Defenders + 1];
        PlayerPhysicalProperties carrierPhysical = LocomotionProfiles.RunningBack;
        PlayerPhysicalProperties defenderPhysical = LocomotionProfiles.Linebacker;
        float carrierSpeed = options.CarrierStartSpeedFactor * carrierPhysical.MaxSprintSpeedMetersPerSecond;
        var carrierStart = new Vector3(-9, 0, 0);
        roster[0] = new PlayerInitialization(
            Pose(new PlayerId(1), new TeamId(1), carrierStart, new Vector3(carrierSpeed, 0, 0), 0),
            carrierPhysical, CarrierController);

        float along = MathF.Max(1f, carrierSpeed * meetingSeconds);
        Vector3 meeting = carrierStart + new Vector3(along, 0, 0);
        float approach = MathF.Min(defenderPhysical.MaxSprintSpeedMetersPerSecond * 0.95f,
            defenderPhysical.MaxSprintSpeedMetersPerSecond);
        float distance = approach * meetingSeconds;
        for (int i = 1; i < roster.Length; i++)
        {
            // Extra defenders fan by a few degrees so they still converge on the same meeting point.
            float bearing = angle + (i - 1) * 8f * MathF.PI / 180f;
            var offset = new Vector3(distance * SimMath.Cos(bearing), distance * SimMath.Sin(bearing), 0);
            Vector3 position = meeting + offset;
            Vector2 towardMeeting = new(-offset.X, -offset.Y);
            float length = towardMeeting.Length();
            Vector3 velocity = length > 1e-3f
                ? new Vector3(towardMeeting.X / length, towardMeeting.Y / length, 0) * approach
                : Vector3.Zero;
            double facing = SimMath.Atan2((double)-offset.Y, -offset.X);
            roster[i] = new PlayerInitialization(
                Pose(new PlayerId(i + 1), new TeamId(2), position, velocity, facing),
                defenderPhysical, i == 1 ? SecondController : null);
        }

        return roster;
    }

    private static PlayerInitialization[] BuildLineBattle(ContactOptions options)
    {
        // A protected pocket: the quarterback holds the ball at -6 m while blockers set against rushing defenders.
        var roster = new PlayerInitialization[1 + options.Blockers + options.Defenders];
        roster[0] = new PlayerInitialization(
            Pose(new PlayerId(1), new TeamId(1), new Vector3(-6, 0, 0), Vector3.Zero, 0),
            LocomotionProfiles.Quarterback, CarrierController);
        for (int i = 0; i < options.Blockers; i++)
        {
            float lateral = BlockerLateral(i, options.Blockers);
            roster[1 + i] = new PlayerInitialization(
                Pose(new PlayerId(i + 2), new TeamId(1), new Vector3(-4, lateral, 0), Vector3.Zero, 0),
                LocomotionProfiles.OffensiveLineman, i == 0 ? SecondController : null);
        }

        for (int i = 0; i < options.Defenders; i++)
        {
            float lateral = BlockerLateral(i, options.Defenders);
            int id = 1 + options.Blockers + i + 1;
            roster[1 + options.Blockers + i] = new PlayerInitialization(
                Pose(new PlayerId(id), new TeamId(2), new Vector3(-0.5f, lateral, 0), Vector3.Zero, -Math.PI),
                LocomotionProfiles.OffensiveLineman, i == 0 ? ThirdController : null);
        }

        return roster;
    }

    private static PlayerInitialization[] BuildContestedPassing(ContactOptions options, float angle)
    {
        // One receiver releases upfield on a seeded route while defenders drive toward his projected spot.
        var roster = new PlayerInitialization[options.Defenders + 2];
        roster[0] = new PlayerInitialization(
            Pose(new PlayerId(1), new TeamId(1), new Vector3(-8, 0, 0), Vector3.Zero, 0),
            LocomotionProfiles.Quarterback, CarrierController);
        roster[1] = new PlayerInitialization(
            Pose(new PlayerId(2), new TeamId(1), new Vector3(-7, -6, 0), Vector3.Zero, 0),
            LocomotionProfiles.WideReceiver, null);
        for (int i = 0; i < options.Defenders; i++)
        {
            float spread = DefenderSpread(i, options.Defenders);
            Vector3 position = new(-1.5f + 2.5f * SimMath.Cos(angle), spread - 2.5f * SimMath.Sin(angle), 0);
            roster[2 + i] = new PlayerInitialization(
                Pose(new PlayerId(i + 3), new TeamId(2), position, Vector3.Zero, Math.PI),
                LocomotionProfiles.Linebacker, null);
        }

        return roster;
    }

    private static PlayerInitialization[] BuildCarrierContact(ContactOptions options, float angle)
    {
        // The carrier bursts through an optional blocking wedge into converging defenders.
        var roster = new PlayerInitialization[1 + options.Blockers + options.Defenders];
        float carrierSpeed = options.CarrierStartSpeedFactor * LocomotionProfiles.RunningBack.MaxSprintSpeedMetersPerSecond;
        roster[0] = new PlayerInitialization(
            Pose(new PlayerId(1), new TeamId(1), new Vector3(-9, 0, 0), new Vector3(carrierSpeed, 0, 0), 0),
            LocomotionProfiles.RunningBack, CarrierController);
        for (int i = 0; i < options.Blockers; i++)
        {
            float lateral = BlockerLateral(i, Math.Max(1, options.Blockers));
            roster[1 + i] = new PlayerInitialization(
                Pose(new PlayerId(i + 2), new TeamId(1), new Vector3(-6, lateral, 0), Vector3.Zero, 0),
                LocomotionProfiles.OffensiveLineman, null);
        }

        for (int i = 0; i < options.Defenders; i++)
        {
            // Defenders spread laterally across the carrier's path; the angle shifts their depth line.
            float spread = DefenderSpread(i, options.Defenders);
            Vector3 position = new(-9 + 7 * SimMath.Cos(angle), spread, 0);
            int id = 1 + options.Blockers + i + 1;
            roster[1 + options.Blockers + i] = new PlayerInitialization(
                Pose(new PlayerId(id), new TeamId(2), position, Vector3.Zero, -Math.PI),
                i % 3 == 2 ? LocomotionProfiles.OffensiveLineman : LocomotionProfiles.Linebacker, null);
        }

        return roster;
    }

    private static float BlockerLateral(int index, int count) => count switch
    {
        <= 0 => 0,
        1 => 0,
        2 => index == 0 ? -1.6f : 1.6f,
        _ => -3.2f + 3.2f * index
    };

    private static float DefenderSpread(int index, int count) => count switch
    {
        <= 0 => 0,
        1 => 0,
        // Large rosters compress laterally so every defender starts inside the practice runoff.
        _ => (index - (count - 1) / 2f) * Math.Min(3.2f, 40f / (count - 1))
    };

    private static PlayerSnapshot Pose(PlayerId id, TeamId team, Vector3 position, Vector3 velocity, double heading) =>
        new(new EntityId(id.Value), id, team, position, velocity, FieldCoordinates.NormalizeHeadingRadians(heading));
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Teams;

/// <summary>
/// Validates a fictional team document beyond the structural contract: coherent 46-player roster depth,
/// formation compatibility, realistic position-appropriate attributes, unique attribute payloads and
/// dedicated kicking specialists. Validation is pure and owns no file-system access.
/// </summary>
public static class TeamValidator
{
    /// <summary>Roster size required by the M6 exhibition content set.</summary>
    public const int RequiredRosterSize = 46;

    /// <summary>Validates a team or throws <see cref="InvalidDataException"/> with every discovered problem.</summary>
    public static void Validate(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);
        try
        {
            team.Validate();
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Team validation: " + exception.Message, exception);
        }

        var errors = new List<string>();
        ValidateIdentity(team, errors);
        ValidateRosterSize(team, errors);
        ValidateFormationCompatibility(team, errors);
        ValidateDepthOrders(team, errors);
        ValidateNames(team, errors);
        ValidateAttributes(team, errors);
        ValidateSpecialists(team, errors);
        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                $"Team validation failed for '{team.Id}': " + string.Join("; ", errors));
        }
    }

    /// <summary>Kicking-specialist ordering used by the depth chart. Accuracy and consistency lead.</summary>
    internal static float KickerScore(KickerAttributes attributes) =>
        (attributes.Accuracy * 0.45f) + (attributes.Consistency * 0.3f) +
        (attributes.Technique * 0.15f) + (attributes.LegStrength * 0.1f);

    /// <summary>Punting-specialist ordering used by the depth chart. Leg strength leads.</summary>
    internal static float PunterScore(KickerAttributes attributes) =>
        (attributes.LegStrength * 0.5f) + (attributes.Technique * 0.25f) +
        (attributes.Consistency * 0.15f) + (attributes.Accuracy * 0.1f);

    private static void ValidateIdentity(TeamDefinition team, List<string> errors)
    {
        if (string.Equals(team.PrimaryColorHex, team.SecondaryColorHex, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(team.PrimaryColorHex, team.AccentColorHex, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(team.SecondaryColorHex, team.AccentColorHex, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("primary, secondary and accent colors must all differ");
        }

        if (!team.LogoAssetPath.EndsWith(".svg", StringComparison.Ordinal))
        {
            errors.Add("logo asset path must name a lowercase .svg file");
        }
    }

    private static void ValidateRosterSize(TeamDefinition team, List<string> errors)
    {
        if (team.Roster.Length != RequiredRosterSize)
        {
            errors.Add($"roster must contain exactly {RequiredRosterSize} players; found {team.Roster.Length}");
        }
    }

    private static void ValidateFormationCompatibility(TeamDefinition team, List<string> errors)
    {
        RequireRole(team, PositionRole.Quarterback, 2, "quarterbacks", errors);
        RequireRole(team, PositionRole.RunningBack, 3, "running backs", errors);
        RequireRole(team, PositionRole.Receiver, 5, "wide receivers", errors);
        RequireRole(team, PositionRole.TightEnd, 2, "tight ends", errors);
        RequireRole(team, PositionRole.Center, 2, "centers", errors);
        RequireRole(team, PositionRole.Guard, 4, "guards", errors);
        RequireRole(team, PositionRole.Tackle, 4, "tackles", errors);
        RequireRole(team, PositionRole.End, 4, "defensive ends", errors);
        RequireRole(team, PositionRole.DefensiveTackle, 4, "defensive tackles", errors);
        RequireRole(team, PositionRole.Linebacker, 6, "linebackers", errors);
        RequireRole(team, PositionRole.Cornerback, 5, "cornerbacks", errors);
        RequireRole(team, PositionRole.Safety, 4, "safeties", errors);
    }

    private static void RequireRole(
        TeamDefinition team, PositionRole role, int minimum, string label, List<string> errors)
    {
        int count = team.Roster.Count(player => player.PrimaryRole == role);
        if (count < minimum)
        {
            errors.Add($"formation compatibility needs at least {minimum} {label}; found {count}");
        }
    }

    private static void ValidateDepthOrders(TeamDefinition team, List<string> errors)
    {
        foreach (IGrouping<PositionRole, RosterPlayerDefinition> group in team.Roster.GroupBy(player => player.PrimaryRole))
        {
            int[] orders = [.. group.Select(player => player.DepthOrder).Order()];
            for (int index = 0; index < orders.Length; index++)
            {
                if (orders[index] != index + 1)
                {
                    errors.Add($"{group.Key} depth orders must run contiguously from 1");
                    break;
                }
            }
        }
    }

    private static void ValidateNames(TeamDefinition team, List<string> errors)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RosterPlayerDefinition player in team.Roster)
        {
            if (!names.Add(player.Name))
            {
                errors.Add($"player name '{player.Name}' is duplicated");
            }
        }
    }

    private static void ValidateAttributes(TeamDefinition team, List<string> errors)
    {
        var signatures = new Dictionary<AttributeSignature, string>();
        foreach (RosterPlayerDefinition player in team.Roster)
        {
            ValidatePhysical(player, errors);
            ValidateRoleAttributes(player, errors);
            var signature = new AttributeSignature(
                player.Physical, player.Contact, player.Catch, player.Quarterback, player.Intelligence, player.Kicker);
            if (signatures.TryGetValue(signature, out string? cloneOf))
            {
                errors.Add($"player '{player.Name}' clones the attributes of '{cloneOf}'");
            }
            else
            {
                signatures.Add(signature, player.Name);
            }
        }
    }

    private static void ValidatePhysical(RosterPlayerDefinition player, List<string> errors)
    {
        PlayerPhysicalProperties physical = player.Physical;
        string label = $"{player.Name} ({player.PrimaryRole})";
        Require(errors, physical.MassKilograms is >= 55 and <= 180, $"{label} mass must be 55-180 kg");
        Require(errors, physical.HeightMeters is >= 1.6f and <= 2.1f, $"{label} height must be 1.6-2.1 m");
        Require(
            errors, physical.MaxSpeedMetersPerSecond is >= 3.5f and <= 9f,
            $"{label} max speed must be 3.5-9 m/s");
        Require(
            errors, physical.MaxSprintSpeedMetersPerSecond is >= 4f and <= 10.5f,
            $"{label} sprint speed must be 4-10.5 m/s");
        Require(
            errors, physical.AccelerationMetersPerSecondSquared is >= 2f and <= 12f,
            $"{label} acceleration must be 2-12 m/s^2");
        Require(
            errors, physical.BrakingMetersPerSecondSquared is >= 2f and <= 12f,
            $"{label} braking must be 2-12 m/s^2");
        Require(
            errors, physical.TurnRateRadiansPerSecond is >= 2f and <= 12f,
            $"{label} turn rate must be 2-12 rad/s");
        Require(
            errors, physical.GroundTraction is >= 0.9f and <= 1.1f,
            $"{label} ground traction must be 0.9-1.1");
    }

    private static void ValidateRoleAttributes(RosterPlayerDefinition player, List<string> errors)
    {
        string label = $"{player.Name} ({player.PrimaryRole})";
        switch (player.PrimaryRole)
        {
            case PositionRole.Quarterback:
                Require(errors, player.Physical.MassKilograms is >= 80 and <= 125, $"{label} mass must be 80-125 kg");
                Require(
                    errors, player.Quarterback.MaximumThrowMetersPerSecond is >= 20 and <= 42,
                    $"{label} throw speed must be 20-42 m/s");
                Require(errors, player.Quarterback.Accuracy >= 0.55f, $"{label} accuracy must be at least 0.55");
                break;
            case PositionRole.RunningBack:
                Require(errors, player.Physical.MassKilograms is >= 80 and <= 120, $"{label} mass must be 80-120 kg");
                Require(
                    errors, player.Physical.MaxSprintSpeedMetersPerSecond >= 7.5f,
                    $"{label} sprint speed must be at least 7.5 m/s");
                Require(errors, player.Contact.BallSecurity >= 0.75f, $"{label} ball security must be at least 0.75");
                break;
            case PositionRole.Receiver:
                Require(errors, player.Physical.MassKilograms is >= 65 and <= 105, $"{label} mass must be 65-105 kg");
                Require(
                    errors, player.Physical.MaxSprintSpeedMetersPerSecond >= 8f,
                    $"{label} sprint speed must be at least 8 m/s");
                Require(errors, player.Catch.Hands >= 0.65f, $"{label} hands must be at least 0.65");
                break;
            case PositionRole.TightEnd:
                Require(errors, player.Physical.MassKilograms is >= 95 and <= 135, $"{label} mass must be 95-135 kg");
                Require(errors, player.Catch.Hands >= 0.6f, $"{label} hands must be at least 0.6");
                break;
            case PositionRole.Center:
            case PositionRole.Guard:
            case PositionRole.Tackle:
                Require(
                    errors, player.Physical.MassKilograms is >= 120 and <= 175,
                    $"{label} mass must be 120-175 kg");
                Require(errors, player.Contact.Strength >= 0.65f, $"{label} strength must be at least 0.65");
                Require(
                    errors, player.Contact.BlockTechnique >= 0.65f,
                    $"{label} block technique must be at least 0.65");
                break;
            case PositionRole.End:
                Require(
                    errors, player.Physical.MassKilograms is >= 100 and <= 150,
                    $"{label} mass must be 100-150 kg");
                Require(errors, player.Contact.Strength >= 0.65f, $"{label} strength must be at least 0.65");
                break;
            case PositionRole.DefensiveTackle:
                Require(
                    errors, player.Physical.MassKilograms is >= 115 and <= 170,
                    $"{label} mass must be 115-170 kg");
                Require(errors, player.Contact.Strength >= 0.7f, $"{label} strength must be at least 0.7");
                break;
            case PositionRole.Linebacker:
                Require(
                    errors, player.Physical.MassKilograms is >= 90 and <= 130,
                    $"{label} mass must be 90-130 kg");
                Require(
                    errors, player.Contact.TackleTechnique >= 0.65f,
                    $"{label} tackle technique must be at least 0.65");
                break;
            case PositionRole.Cornerback:
                Require(errors, player.Physical.MassKilograms is >= 70 and <= 100, $"{label} mass must be 70-100 kg");
                Require(
                    errors, player.Physical.MaxSprintSpeedMetersPerSecond >= 8f,
                    $"{label} sprint speed must be at least 8 m/s");
                Require(
                    errors, player.Contact.Anticipation >= 0.65f,
                    $"{label} anticipation must be at least 0.65");
                break;
            case PositionRole.Safety:
                Require(
                    errors, player.Physical.MassKilograms is >= 80 and <= 115,
                    $"{label} mass must be 80-115 kg");
                Require(errors, player.Contact.TackleTechnique >= 0.7f, $"{label} tackle technique must be at least 0.7");
                Require(
                    errors, player.Contact.Anticipation >= 0.65f,
                    $"{label} anticipation must be at least 0.65");
                break;
            case PositionRole.Fullback:
                Require(
                    errors, player.Physical.MassKilograms is >= 95 and <= 135,
                    $"{label} mass must be 95-135 kg");
                Require(errors, player.Contact.Strength >= 0.7f, $"{label} strength must be at least 0.7");
                break;
            default:
                break;
        }
    }

    private static void ValidateSpecialists(TeamDefinition team, List<string> errors)
    {
        RosterPlayerDefinition[] specialists = [.. team.Roster.Where(player => player.Kicker is not null)];
        if (specialists.Length < 2)
        {
            errors.Add("at least one kicker and one punter must carry kicking attributes");
            return;
        }

        RosterPlayerDefinition kicker = SelectSpecialist(specialists, punter: false);
        RosterPlayerDefinition punter = SelectSpecialist(
            specialists.Where(player => player.PlayerId != kicker.PlayerId), punter: true);
        if (KickerScore(kicker.Kicker!) < 0.68f)
        {
            errors.Add($"'{kicker.Name}' does not have a credible place-kicking profile");
        }

        if (PunterScore(punter.Kicker!) < 0.68f)
        {
            errors.Add($"'{punter.Name}' does not have a credible punting profile");
        }

        if (kicker.PlayerId == punter.PlayerId)
        {
            errors.Add("place-kicking and punting profiles must be carried by different players");
        }
    }

    private static RosterPlayerDefinition SelectSpecialist(
        IEnumerable<RosterPlayerDefinition> specialists, bool punter)
    {
        return punter
            ? specialists.OrderByDescending(player => PunterScore(player.Kicker!))
                .ThenBy(player => player.DepthOrder)
                .ThenBy(player => player.PlayerId.Value)
                .First()
            : specialists.OrderByDescending(player => KickerScore(player.Kicker!))
                .ThenBy(player => player.DepthOrder)
                .ThenBy(player => player.PlayerId.Value)
                .First();
    }

    private static void Require(List<string> errors, bool condition, string message)
    {
        if (!condition)
        {
            errors.Add(message);
        }
    }

    private readonly record struct AttributeSignature(
        PlayerPhysicalProperties Physical,
        ContactAttributes Contact,
        CatchAttributes Catch,
        QuarterbackAttributes Quarterback,
        PlayerIntelligenceProfile Intelligence,
        KickerAttributes? Kicker);
}

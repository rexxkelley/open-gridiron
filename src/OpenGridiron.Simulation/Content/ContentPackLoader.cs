// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Content;

/// <summary>
/// Validates a bounded, versioned gameplay pack and resolves it to immutable match inputs.
/// Loading is data-only: it performs no script or plugin execution and never mutates global state.
/// </summary>
public static class ContentPackLoader
{
    public const string ManifestFileName = "manifest.json";

    private const string FieldKind = "field";
    private const string PlayersKind = "players";

    private static readonly string[] RequiredResourceKinds = [FieldKind, PlayersKind];

    /// <summary>Loads <c>manifest.json</c> from the supplied pack directory.</summary>
    public static ContentLoadResult Load(string packDirectoryPath)
    {
        ArgumentNullException.ThrowIfNull(packDirectoryPath);
        var diagnostics = new List<ContentDiagnostic>();
        if (string.IsNullOrWhiteSpace(packDirectoryPath))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.PackPathInvalid, "path", "A pack directory path is required."));
            return Failure(diagnostics);
        }

        string root;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packDirectoryPath));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.PackPathInvalid, "path", "The pack directory path is not a valid file-system path."));
            return Failure(diagnostics);
        }

        if (!Directory.Exists(root))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.PackNotFound, "path", "The pack directory does not exist."));
            return Failure(diagnostics);
        }

        string manifestPath = Path.Combine(root, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.ManifestMissing, "manifest", "The pack directory has no manifest.json."));
            return Failure(diagnostics);
        }

        if (ContentPathPolicy.ContainsLink(root, manifestPath))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnsafePath, "manifest", "The manifest must not be a file-system link."));
            return Failure(diagnostics);
        }

        byte[]? manifestBytes = ReadBounded(
            manifestPath,
            ContentLimits.MaximumManifestBytes,
            "manifest",
            ContentDiagnosticCodes.ManifestTooLarge,
            ContentDiagnosticCodes.ManifestUnreadable,
            diagnostics);
        if (manifestBytes is null)
        {
            return Failure(diagnostics);
        }

        ManifestDocument? manifest = ContentJson.Deserialize<ManifestDocument>(manifestBytes, "manifest", diagnostics);
        if (manifest is null)
        {
            return Failure(diagnostics);
        }

        if (!ValidateManifestIdentity(manifest, diagnostics, out ResolvedTeam[] teams))
        {
            return Failure(diagnostics);
        }

        if (!ValidateResourceDeclarations(manifest.Resources, diagnostics))
        {
            return Failure(diagnostics);
        }

        var resourceBytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (ResourceDocument resource in manifest.Resources)
        {
            if (!TryLoadResource(root, resource, resourceBytes, diagnostics))
            {
                continue;
            }
        }

        if (diagnostics.Count != 0)
        {
            return Failure(diagnostics);
        }

        ResourceDocument fieldResource = manifest.Resources.Find(static item => item.Kind == FieldKind)!;
        ResourceDocument playersResource = manifest.Resources.Find(static item => item.Kind == PlayersKind)!;
        FieldDocument? field = ContentJson.Deserialize<FieldDocument>(
            resourceBytes[FieldKind], fieldResource.Path, diagnostics);
        PlayersDocument? players = ContentJson.Deserialize<PlayersDocument>(
            resourceBytes[PlayersKind], playersResource.Path, diagnostics);
        if (field is null || players is null)
        {
            return Failure(diagnostics);
        }

        if (!ValidateField(field, fieldResource.Path, diagnostics, out FieldDimensions? fieldDimensions))
        {
            return Failure(diagnostics);
        }

        if (!ValidatePlayers(players, playersResource.Path, teams, fieldDimensions!, diagnostics))
        {
            return Failure(diagnostics);
        }

        var configuration = new SimulationConfiguration(
            ContentLimits.SupportedSchemaVersion, manifest.TickRateHz, fieldDimensions!);
        ResolvedPlayer[] resolvedPlayers = BuildPlayers(players, teams);
        var resourceDigests = new ContentDigest.ResourceDigest[manifest.Resources.Count];
        for (int i = 0; i < resourceDigests.Length; i++)
        {
            ResourceDocument resource = manifest.Resources[i];
            resourceDigests[i] = new ContentDigest.ResourceDigest(resource.Kind, resource.Path, resource.Sha256);
        }

        var playerDigests = new ContentDigest.PlayerDigest[resolvedPlayers.Length];
        for (int i = 0; i < playerDigests.Length; i++)
        {
            ResolvedPlayer player = resolvedPlayers[i];
            playerDigests[i] = new ContentDigest.PlayerDigest(
                player.Pose.PlayerId.Value,
                player.Pose.EntityId.Value,
                player.Pose.TeamId.Value,
                player.StablePlayerId,
                player.Position);
        }

        string digest = ContentDigest.Compute(
            manifest.PackId,
            manifest.Revision,
            manifest.RulesId,
            manifest.TickRateHz,
            resourceDigests,
            teams,
            playerDigests);
        var pack = new ResolvedContentPack(
            manifest.PackId,
            manifest.Revision,
            manifest.SchemaVersion,
            manifest.RulesId,
            configuration,
            Array.AsReadOnly(teams),
            Array.AsReadOnly(resolvedPlayers),
            digest);
        return ContentLoadResult.Success(pack);
    }

    private static bool ValidateManifestIdentity(
        ManifestDocument manifest, List<ContentDiagnostic> diagnostics, out ResolvedTeam[] teams)
    {
        teams = [];
        if (manifest.SchemaVersion != ContentLimits.SupportedSchemaVersion)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnsupportedSchema,
                "manifest.schemaVersion",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Only manifest schema version {ContentLimits.SupportedSchemaVersion} is supported.")));
        }

        ValidateStableId(manifest.PackId, "packId", "manifest.packId", diagnostics);
        if (manifest.Revision is < 1 or > 1_000_000)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.OutOfBounds, "manifest.revision", "Revision must be between 1 and 1000000."));
        }

        ValidateStableId(manifest.RulesId, "rulesId", "manifest.rulesId", diagnostics, requireNamespaceSeparator: false);
        if (manifest.TickRateHz is < ContentLimits.MinimumTickRateHz or > ContentLimits.MaximumTickRateHz)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.OutOfBounds,
                "manifest.tickRateHz",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Tick rate must be between {ContentLimits.MinimumTickRateHz} and {ContentLimits.MaximumTickRateHz} Hz.")));
        }

        ValidateUnit(manifest.Units.Length, "meter", "manifest.units.length", diagnostics);
        ValidateUnit(manifest.Units.Mass, "kilogram", "manifest.units.mass", diagnostics);
        ValidateUnit(manifest.Units.Angle, "radian", "manifest.units.angle", diagnostics);
        ValidateUnit(manifest.Units.Time, "second", "manifest.units.time", diagnostics);

        if (manifest.Teams.Count is < 1 or > ContentLimits.MaximumTeams)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.OutOfBounds,
                "manifest.teams",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A pack must declare between 1 and {ContentLimits.MaximumTeams} teams.")));
            return false;
        }

        var stableTeamIds = new HashSet<string>(StringComparer.Ordinal);
        var resolvedTeams = new List<ResolvedTeam>(manifest.Teams.Count);
        for (int i = 0; i < manifest.Teams.Count; i++)
        {
            TeamDocument team = manifest.Teams[i];
            string location = string.Create(CultureInfo.InvariantCulture, $"manifest.teams[{i}]");
            if (!ValidateStableId(team.TeamId, "teamId", location + ".teamId", diagnostics))
            {
                continue;
            }

            if (!stableTeamIds.Add(team.TeamId))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.DuplicateId,
                    location + ".teamId",
                    $"Duplicate stable team ID '{team.TeamId}'."));
                continue;
            }

            if (!ValidateDisplayName(team.DisplayName, location + ".displayName", diagnostics))
            {
                continue;
            }

            resolvedTeams.Add(new ResolvedTeam(i + 1, team.TeamId, team.DisplayName));
        }

        teams = [.. resolvedTeams];
        return diagnostics.Count == 0;
    }

    private static bool ValidateResourceDeclarations(
        List<ResourceDocument> resources, List<ContentDiagnostic> diagnostics)
    {
        if (resources.Count is < 1 or > ContentLimits.MaximumResources)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.OutOfBounds,
                "manifest.resources",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A pack must declare between 1 and {ContentLimits.MaximumResources} resources.")));
            return false;
        }

        var kinds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < resources.Count; i++)
        {
            ResourceDocument resource = resources[i];
            string location = string.Create(CultureInfo.InvariantCulture, $"manifest.resources[{i}]");
            if (resource.Kind is not (FieldKind or PlayersKind))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.InvalidValue,
                    location + ".kind",
                    "Resource kind must be 'field' or 'players'."));
            }
            else if (!kinds.Add(resource.Kind))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.DuplicateResource,
                    location + ".kind",
                    $"Duplicate '{resource.Kind}' resource."));
            }

            string? pathProblem = ContentPathPolicy.ValidateRelativePath(resource.Path);
            if (pathProblem is not null)
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.UnsafePath, location + ".path", pathProblem));
            }

            if (!IsSha256(resource.Sha256))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.InvalidValue,
                    location + ".sha256",
                    "Resource digests must be 64 lowercase hexadecimal characters."));
            }
        }

        foreach (string requiredKind in RequiredResourceKinds)
        {
            if (!kinds.Contains(requiredKind))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.ResourceMissing,
                    "manifest.resources",
                    $"The manifest must declare one '{requiredKind}' resource."));
            }
        }

        return diagnostics.Count == 0;
    }

    private static bool TryLoadResource(
        string root,
        ResourceDocument resource,
        Dictionary<string, byte[]> loaded,
        List<ContentDiagnostic> diagnostics)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Path.Combine(root, resource.Path));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnsafePath, resource.Path, "The resource path is not a valid file-system path."));
            return false;
        }

        if (!ContentPathPolicy.IsWithinRoot(root, fullPath))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnsafePath, resource.Path, "The resource path escapes the pack directory."));
            return false;
        }

        if (!File.Exists(fullPath))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.ResourceMissing, resource.Path, "The declared resource file does not exist."));
            return false;
        }

        if (ContentPathPolicy.ContainsLink(root, fullPath))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnsafePath, resource.Path, "Resources must not be file-system links."));
            return false;
        }

        byte[]? bytes = ReadBounded(
            fullPath,
            ContentLimits.MaximumResourceBytes,
            resource.Path,
            ContentDiagnosticCodes.ResourceTooLarge,
            ContentDiagnosticCodes.ResourceUnreadable,
            diagnostics);
        if (bytes is null)
        {
            return false;
        }

        string actualDigest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actualDigest, resource.Sha256, StringComparison.Ordinal))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.ResourceHashMismatch,
                resource.Path,
                "The resource bytes do not match the digest declared in the manifest."));
            return false;
        }

        loaded[resource.Kind] = bytes;
        return true;
    }

    private static bool ValidateField(
        FieldDocument field, string location, List<ContentDiagnostic> diagnostics, out FieldDimensions? dimensions)
    {
        dimensions = null;
        if (field.SchemaVersion != ContentLimits.SupportedSchemaVersion)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnsupportedSchema,
                location + ".schemaVersion",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Only field schema version {ContentLimits.SupportedSchemaVersion} is supported.")));
            return false;
        }

        bool valid = ValidateFiniteRange(
            field.GoalLineDistanceMeters,
            ContentLimits.MinimumGoalLineDistanceMeters,
            ContentLimits.MaximumGoalLineDistanceMeters,
            location + ".goalLineDistanceMeters",
            "goal-line distance",
            diagnostics);
        valid &= ValidateFiniteRange(
            field.EndZoneDepthMeters,
            ContentLimits.MinimumEndZoneDepthMeters,
            ContentLimits.MaximumEndZoneDepthMeters,
            location + ".endZoneDepthMeters",
            "end-zone depth",
            diagnostics);
        valid &= ValidateFiniteRange(
            field.WidthMeters,
            ContentLimits.MinimumFieldWidthMeters,
            ContentLimits.MaximumFieldWidthMeters,
            location + ".widthMeters",
            "field width",
            diagnostics);
        if (!valid)
        {
            return false;
        }

        dimensions = new FieldDimensions(
            field.GoalLineDistanceMeters, field.EndZoneDepthMeters, field.WidthMeters);
        return true;
    }

    private static bool ValidatePlayers(
        PlayersDocument players,
        string location,
        ResolvedTeam[] teams,
        FieldDimensions field,
        List<ContentDiagnostic> diagnostics)
    {
        if (players.SchemaVersion != ContentLimits.SupportedSchemaVersion)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnsupportedSchema,
                location + ".schemaVersion",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Only player schema version {ContentLimits.SupportedSchemaVersion} is supported.")));
            return false;
        }

        if (players.Players.Count is < 1 or > ContentLimits.MaximumPlayers)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.OutOfBounds,
                location + ".players",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A pack must declare between 1 and {ContentLimits.MaximumPlayers} players.")));
            return false;
        }

        var teamIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (ResolvedTeam team in teams)
        {
            if (team is not null)
            {
                teamIds.Add(team.StableTeamId);
            }
        }

        var playerIds = new HashSet<string>(StringComparer.Ordinal);
        double maximumX = field.EndLineXMeters + ContentLimits.AlignmentMarginMeters;
        double maximumY = field.SidelineYMeters + ContentLimits.AlignmentMarginMeters;
        for (int i = 0; i < players.Players.Count; i++)
        {
            PlayerDocument player = players.Players[i];
            string itemLocation = string.Create(CultureInfo.InvariantCulture, $"{location}.players[{i}]");
            bool valid = ValidateStableId(player.PlayerId, "playerId", itemLocation + ".playerId", diagnostics);
            if (valid && !playerIds.Add(player.PlayerId))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.DuplicateId,
                    itemLocation + ".playerId",
                    $"Duplicate stable player ID '{player.PlayerId}'."));
                valid = false;
            }

            valid &= ValidateDisplayName(player.DisplayName, itemLocation + ".displayName", diagnostics);
            if (!ContentLimits.IsAllowedPosition(player.Position))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.InvalidValue,
                    itemLocation + ".position",
                    "Position must be a supported M0 position token."));
                valid = false;
            }

            if (!teamIds.Contains(player.TeamId))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.UnresolvedReference,
                    itemLocation + ".teamId",
                    $"Team ID '{player.TeamId}' is not declared in the manifest."));
                valid = false;
            }

            valid &= ValidateFiniteRange(
                player.Alignment.XMeters, -maximumX, maximumX, itemLocation + ".alignment.xMeters", "alignment x", diagnostics);
            valid &= ValidateFiniteRange(
                player.Alignment.YMeters, -maximumY, maximumY, itemLocation + ".alignment.yMeters", "alignment y", diagnostics);
            if (!double.IsFinite(player.Alignment.HeadingRadians))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.NonFinite,
                    itemLocation + ".alignment.headingRadians",
                    "Heading must be a finite number of radians."));
                valid = false;
            }
            else if (player.Alignment.HeadingRadians is < -Math.PI or >= Math.PI)
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.OutOfBounds,
                    itemLocation + ".alignment.headingRadians",
                    "Heading must be in [-pi, pi) radians."));
                valid = false;
            }

            valid &= ValidateFiniteRange(
                player.Physical.MassKilograms,
                ContentLimits.MinimumMassKilograms,
                ContentLimits.MaximumMassKilograms,
                itemLocation + ".physical.massKilograms",
                "mass",
                diagnostics);
            valid &= ValidateFiniteRange(
                player.Physical.MaxSpeedMetersPerSecond,
                ContentLimits.MinimumSpeedMetersPerSecond,
                ContentLimits.MaximumSpeedMetersPerSecond,
                itemLocation + ".physical.maxSpeedMetersPerSecond",
                "maximum speed",
                diagnostics);
            valid &= ValidateFiniteRange(
                player.Physical.MaxSprintSpeedMetersPerSecond,
                ContentLimits.MinimumSpeedMetersPerSecond,
                ContentLimits.MaximumSprintSpeedMetersPerSecond,
                itemLocation + ".physical.maxSprintSpeedMetersPerSecond",
                "maximum sprint speed",
                diagnostics);
            valid &= ValidateFiniteRange(
                player.Physical.AccelerationMetersPerSecondSquared,
                ContentLimits.MinimumAccelerationMetersPerSecondSquared,
                ContentLimits.MaximumAccelerationMetersPerSecondSquared,
                itemLocation + ".physical.accelerationMetersPerSecondSquared",
                "acceleration",
                diagnostics);
            valid &= ValidateFiniteRange(
                player.Physical.BrakingMetersPerSecondSquared,
                ContentLimits.MinimumBrakingMetersPerSecondSquared,
                ContentLimits.MaximumBrakingMetersPerSecondSquared,
                itemLocation + ".physical.brakingMetersPerSecondSquared",
                "braking",
                diagnostics);
            valid &= ValidateFiniteRange(
                player.Physical.TurnRateRadiansPerSecond,
                ContentLimits.MinimumTurnRateRadiansPerSecond,
                ContentLimits.MaximumTurnRateRadiansPerSecond,
                itemLocation + ".physical.turnRateRadiansPerSecond",
                "turn rate",
                diagnostics);
            if (valid && player.Physical.MaxSprintSpeedMetersPerSecond < player.Physical.MaxSpeedMetersPerSecond)
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.OutOfBounds,
                    itemLocation + ".physical.maxSprintSpeedMetersPerSecond",
                    "Maximum sprint speed must be at least the maximum regular speed."));
            }
        }

        return diagnostics.Count == 0;
    }

    private static ResolvedPlayer[] BuildPlayers(PlayersDocument players, ResolvedTeam[] teams)
    {
        var teamIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (ResolvedTeam team in teams)
        {
            teamIds.Add(team.StableTeamId, team.TeamId);
        }

        PlayerDocument[] ordered = players.Players
            .OrderBy(static player => player.PlayerId, StringComparer.Ordinal)
            .ToArray();
        var resolved = new ResolvedPlayer[ordered.Length];
        for (int i = 0; i < ordered.Length; i++)
        {
            PlayerDocument player = ordered[i];
            int id = i + 1;
            var pose = new PlayerSnapshot(
                new EntityId(id),
                new PlayerId(id),
                new TeamId(teamIds[player.TeamId]),
                new Vector3((float)player.Alignment.XMeters, (float)player.Alignment.YMeters, 0f),
                Vector3.Zero,
                FieldCoordinates.NormalizeHeadingRadians(player.Alignment.HeadingRadians));
            var physical = new PlayerPhysicalProperties(
                (float)player.Physical.MassKilograms,
                (float)player.Physical.MaxSpeedMetersPerSecond,
                (float)player.Physical.MaxSprintSpeedMetersPerSecond,
                (float)player.Physical.AccelerationMetersPerSecondSquared,
                (float)player.Physical.BrakingMetersPerSecondSquared,
                (float)player.Physical.TurnRateRadiansPerSecond);
            resolved[i] = new ResolvedPlayer(
                player.PlayerId, player.TeamId, player.DisplayName, player.Position, pose, physical);
        }

        return resolved;
    }

    private static byte[]? ReadBounded(
        string fullPath,
        int maximumBytes,
        string location,
        string tooLargeCode,
        string unreadableCode,
        List<ContentDiagnostic> diagnostics)
    {
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = stream.Length;
            if (length > maximumBytes)
            {
                diagnostics.Add(new ContentDiagnostic(
                    tooLargeCode,
                    location,
                    string.Create(CultureInfo.InvariantCulture, $"The file exceeds the {maximumBytes}-byte limit.")));
                return null;
            }

            var bytes = new byte[(int)length];
            int filled = 0;
            while (filled < bytes.Length)
            {
                int read = stream.Read(bytes, filled, bytes.Length - filled);
                if (read == 0)
                {
                    break;
                }

                filled += read;
            }

            if (filled != bytes.Length || stream.ReadByte() != -1)
            {
                diagnostics.Add(new ContentDiagnostic(
                    unreadableCode,
                    location,
                    "The file changed while it was being read or could not be read completely."));
                return null;
            }

            return bytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            diagnostics.Add(new ContentDiagnostic(
                unreadableCode, location, "The file could not be read."));
            return null;
        }
    }

    private static bool ValidateUnit(
        string actual, string expected, string location, List<ContentDiagnostic> diagnostics)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.UnitMismatch,
                location,
                $"Unit must be '{expected}' (SI) for this schema; found '{actual}'."));
            return false;
        }

        return true;
    }

    private static bool ValidateStableId(
        string value,
        string label,
        string location,
        List<ContentDiagnostic> diagnostics,
        bool requireNamespaceSeparator = true)
    {
        string? problem = ContentPathPolicy.ValidateStableId(value, label, requireNamespaceSeparator);
        if (problem is null)
        {
            return true;
        }

        diagnostics.Add(new ContentDiagnostic(ContentDiagnosticCodes.InvalidStableId, location, problem));
        return false;
    }

    private static bool ValidateDisplayName(string value, string location, List<ContentDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value.Trim().Length != value.Length)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.InvalidValue,
                location,
                "Display names must be 1-64 characters without leading or trailing whitespace."));
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.InvalidValue, location, "Display names must not contain control characters."));
                return false;
            }
        }

        return true;
    }

    private static bool ValidateFiniteRange(
        double value,
        double minimum,
        double maximum,
        string location,
        string label,
        List<ContentDiagnostic> diagnostics)
    {
        if (!double.IsFinite(value))
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.NonFinite, location, $"{label} must be finite."));
            return false;
        }

        if (value < minimum || value > maximum)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.OutOfBounds,
                location,
                string.Create(CultureInfo.InvariantCulture, $"{label} must be between {minimum} and {maximum}.")));
            return false;
        }

        return true;
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(static character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static ContentLoadResult Failure(List<ContentDiagnostic> diagnostics)
    {
        ContentDiagnostic[] sorted = diagnostics.Distinct().ToArray();
        Array.Sort(sorted, static (left, right) =>
        {
            int byCode = string.CompareOrdinal(left.Code, right.Code);
            if (byCode != 0)
            {
                return byCode;
            }

            int byLocation = string.CompareOrdinal(left.Location, right.Location);
            return byLocation != 0 ? byLocation : string.CompareOrdinal(left.Message, right.Message);
        });
        return ContentLoadResult.Failure(Array.AsReadOnly(sorted));
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Teams;

/// <summary>
/// Loads and validates the versioned fictional team documents from a content directory. Loading is explicit:
/// the caller supplies the directory (or uses <see cref="LoadDefaultTeams"/>), unknown JSON members are
/// rejected, and every team is checked by <see cref="TeamValidator"/> before it becomes available.
/// </summary>
public sealed class TeamCatalog
{
    /// <summary>File suffix used by team documents.</summary>
    public const string FileSuffix = ".team.json";

    /// <summary>Upper bound for one team document.</summary>
    public const int MaximumDocumentBytes = 512 * 1024;

    private const string DefaultDirectoryRelativePath = "content/base/teams";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 32
    };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 32,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false), new PlayerIdJsonConverter() }
    };

    private readonly ImmutableArray<TeamDefinition> _teams;
    private readonly ImmutableDictionary<string, TeamDefinition> _byId;

    private TeamCatalog(ImmutableArray<TeamDefinition> teams)
    {
        _teams = teams;
        _byId = teams.ToImmutableDictionary(team => team.Id, StringComparer.Ordinal);
    }

    /// <summary>All teams ordered by file name.</summary>
    public ImmutableArray<TeamDefinition> Teams => _teams;

    /// <summary>Number of loaded teams.</summary>
    public int Count => _teams.Length;

    /// <summary>Teams keyed by stable team id.</summary>
    public IReadOnlyDictionary<string, TeamDefinition> ById => _byId;

    /// <summary>Returns the team with the supplied id or throws when it is not part of this catalog.</summary>
    public TeamDefinition Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _byId.TryGetValue(id, out TeamDefinition? team)
            ? team
            : throw new KeyNotFoundException($"TeamCatalog: no team with id '{id}' was loaded.");
    }

    /// <summary>Attempts to find a team by id.</summary>
    public bool TryGet(string id, [NotNullWhen(true)] out TeamDefinition? team)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _byId.TryGetValue(id, out team);
    }

    /// <summary>Loads the checked-in teams relative to the repository or application base directory.</summary>
    public static TeamCatalog LoadDefaultTeams() => LoadDirectory(FindDefaultDirectory());

    /// <summary>Loads every <c>*.team.json</c> document in the supplied directory.</summary>
    public static TeamCatalog LoadDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string fullPath = Path.GetFullPath(directory);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"TeamCatalog: directory '{fullPath}' does not exist.");
        }

        string[] files =
        [
            .. Directory.EnumerateFiles(fullPath, "*" + FileSuffix, SearchOption.TopDirectoryOnly)
                .Where(path => path.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
        ];
        if (files.Length == 0)
        {
            throw new InvalidDataException($"TeamCatalog: no '{FileSuffix}' documents found in '{fullPath}'.");
        }

        var teams = ImmutableArray.CreateBuilder<TeamDefinition>(files.Length);
        foreach (string file in files)
        {
            teams.Add(LoadFile(file));
        }

        return FromTeams(teams.MoveToImmutable(), "directory " + fullPath);
    }

    /// <summary>Creates a catalog from already materialized teams after duplicate and semantic validation.</summary>
    public static TeamCatalog FromTeams(IEnumerable<TeamDefinition> teams)
    {
        ArgumentNullException.ThrowIfNull(teams);
        return FromTeams(ImmutableArray.CreateRange(teams), "supplied teams");
    }

    /// <summary>Loads one team document from the supplied path. The path is the only file-system input.</summary>
    public static TeamDefinition LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("TeamCatalog: team document was not found.", path);
        }

        long length = new FileInfo(path).Length;
        if (length > MaximumDocumentBytes)
        {
            throw new InvalidDataException(
                $"TeamCatalog: '{Path.GetFileName(path)}' exceeds the {MaximumDocumentBytes}-byte limit.");
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new InvalidDataException($"TeamCatalog: '{Path.GetFileName(path)}' could not be read.", exception);
        }

        try
        {
            return Load(bytes);
        }
        catch (InvalidDataException exception)
        {
            const string prefix = "TeamCatalog: ";
            string detail = exception.Message.StartsWith(prefix, StringComparison.Ordinal)
                ? exception.Message[prefix.Length..]
                : exception.Message;
            throw new InvalidDataException(
                $"TeamCatalog: '{Path.GetFileName(path)}' is invalid: {detail}", exception);
        }
    }

    /// <summary>Parses and validates one team document from UTF-8 JSON bytes.</summary>
    public static TeamDefinition Load(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length > MaximumDocumentBytes)
        {
            throw new InvalidDataException($"TeamCatalog: document exceeds the {MaximumDocumentBytes}-byte limit.");
        }

        ReadOnlySpan<byte> json = utf8Json;
        if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF)
        {
            json = json[3..];
        }

        if (json.Length == 0)
        {
            throw new InvalidDataException("TeamCatalog: JSON is malformed: the document is empty.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json.ToArray(), DocumentOptions);
        }
        catch (JsonException exception)
        {
            long line = exception.LineNumber ?? 0;
            long position = exception.BytePositionInLine ?? 0;
            throw new InvalidDataException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"TeamCatalog: JSON is malformed at line {line}, byte {position}."),
                exception);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("TeamCatalog: the document root must be a JSON object.");
            }

            RejectDuplicateMembers(root, "$");
            TeamDefinition? team;
            try
            {
                team = JsonSerializer.Deserialize<TeamDefinition>(root, SerializerOptions);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "TeamCatalog: the document does not match the team contract: " + exception.Message, exception);
            }
            catch (NotSupportedException exception)
            {
                throw new InvalidDataException(
                    "TeamCatalog: the document uses an unsupported team value: " + exception.Message, exception);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException(
                    "TeamCatalog: the document contains an invalid team value: " + exception.Message, exception);
            }

            if (team is null)
            {
                throw new InvalidDataException("TeamCatalog: the document did not contain a team definition.");
            }

            try
            {
                TeamValidator.Validate(team);
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException("TeamCatalog: " + exception.Message, exception);
            }

            return team;
        }
    }

    /// <summary>
    /// Locates the checked-in team directory by walking upward from the application base and current
    /// directories. Supports a repository checkout and an application staged with <c>content/</c>.
    /// </summary>
    public static string FindDefaultDirectory()
    {
        string? found = SearchFrom(AppContext.BaseDirectory) ?? SearchFrom(Environment.CurrentDirectory);
        if (found is not null)
        {
            return found;
        }

        throw new DirectoryNotFoundException(
            $"TeamCatalog: could not locate '{DefaultDirectoryRelativePath}' from the application base " +
            "directory or the current directory.");
    }

    /// <summary>
    /// Writes the canonical, human-readable JSON form of a validated team. The same team value always
    /// produces the same text; the format is used by content tooling and round-trip tests.
    /// </summary>
    public static string Serialize(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);
        TeamValidator.Validate(team);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            WriteTeam(writer, team);
        }

        return Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n") + "\n";
    }

    private static TeamCatalog FromTeams(ImmutableArray<TeamDefinition> teams, string source)
    {
        if (teams.Length == 0)
        {
            throw new InvalidDataException($"TeamCatalog: {source} did not contain any teams.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (TeamDefinition team in teams)
        {
            ArgumentNullException.ThrowIfNull(team);
            try
            {
                TeamValidator.Validate(team);
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException("TeamCatalog: " + exception.Message, exception);
            }

            if (!seen.Add(team.Id))
            {
                throw new InvalidDataException($"TeamCatalog: duplicate team id '{team.Id}' in {source}.");
            }
        }

        return new TeamCatalog(teams);
    }

    private static string? SearchFrom(string start)
    {
        DirectoryInfo? directory;
        try
        {
            directory = new DirectoryInfo(Path.GetFullPath(start));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }

        while (directory is not null)
        {
            if (HasTeamDocuments(Path.Combine(directory.FullName, "content", "base", "teams")))
            {
                return Path.Combine(directory.FullName, "content", "base", "teams");
            }

            if (HasTeamDocuments(Path.Combine(directory.FullName, "base", "teams")))
            {
                return Path.Combine(directory.FullName, "base", "teams");
            }

            if (HasTeamDocuments(Path.Combine(directory.FullName, "teams")))
            {
                return Path.Combine(directory.FullName, "teams");
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static bool HasTeamDocuments(string directory)
    {
        try
        {
            return Directory.Exists(directory) &&
                Directory.EnumerateFiles(directory, "*" + FileSuffix, SearchOption.TopDirectoryOnly).Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void RejectDuplicateMembers(JsonElement element, string location)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                {
                    throw new InvalidDataException(
                        $"TeamCatalog: '{location}' has duplicate member '{property.Name}'.");
                }

                RejectDuplicateMembers(property.Value, location + "." + property.Name);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                RejectDuplicateMembers(item, string.Create(CultureInfo.InvariantCulture, $"{location}[{index}]"));
                index++;
            }
        }
    }

    private static void WriteTeam(Utf8JsonWriter writer, TeamDefinition team)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", team.SchemaVersion);
        writer.WriteString("id", team.Id);
        writer.WriteString("city", team.City);
        writer.WriteString("name", team.Name);
        writer.WriteString("abbreviation", team.Abbreviation);
        writer.WriteString("primaryColorHex", team.PrimaryColorHex);
        writer.WriteString("secondaryColorHex", team.SecondaryColorHex);
        writer.WriteString("accentColorHex", team.AccentColorHex);
        writer.WriteString("logoAssetPath", team.LogoAssetPath);
        writer.WritePropertyName("tendencies");
        WriteTendencies(writer, team.Tendencies);
        writer.WritePropertyName("roster");
        writer.WriteStartArray();
        foreach (RosterPlayerDefinition player in team.Roster)
        {
            WritePlayer(writer, player);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteTendencies(Utf8JsonWriter writer, CoachingTendencies tendencies)
    {
        writer.WriteStartObject();
        writer.WriteNumber("passRate", Clean(tendencies.PassRate));
        writer.WriteNumber("aggression", Clean(tendencies.Aggression));
        writer.WriteNumber("blitzRate", Clean(tendencies.BlitzRate));
        writer.WriteNumber("tempo", Clean(tendencies.Tempo));
        writer.WriteNumber("fourthDownAggression", Clean(tendencies.FourthDownAggression));
        writer.WriteNumber("deepShotRate", Clean(tendencies.DeepShotRate));
        writer.WriteEndObject();
    }

    private static void WritePlayer(Utf8JsonWriter writer, RosterPlayerDefinition player)
    {
        writer.WriteStartObject();
        writer.WriteNumber("playerId", player.PlayerId.Value);
        writer.WriteString("name", player.Name);
        writer.WriteNumber("jerseyNumber", player.JerseyNumber);
        writer.WriteString("primaryRole", player.PrimaryRole.ToString());
        writer.WriteString("archetype", player.Archetype);
        writer.WriteNumber("depthOrder", player.DepthOrder);
        writer.WritePropertyName("physical");
        WritePhysical(writer, player.Physical);
        writer.WritePropertyName("contact");
        WriteContact(writer, player.Contact);
        writer.WritePropertyName("catch");
        WriteCatch(writer, player.Catch);
        writer.WritePropertyName("quarterback");
        WriteQuarterback(writer, player.Quarterback);
        writer.WritePropertyName("intelligence");
        WriteIntelligence(writer, player.Intelligence);
        if (player.Kicker is not null)
        {
            writer.WritePropertyName("kicker");
            WriteKicker(writer, player.Kicker);
        }

        if (player.LeftHanded)
        {
            writer.WriteBoolean("leftHanded", true);
        }

        if (player.LeftFooted)
        {
            writer.WriteBoolean("leftFooted", true);
        }

        writer.WriteEndObject();
    }

    private static void WritePhysical(Utf8JsonWriter writer, PlayerPhysicalProperties physical)
    {
        writer.WriteStartObject();
        writer.WriteNumber("massKilograms", Clean(physical.MassKilograms));
        writer.WriteNumber("maxSpeedMetersPerSecond", Clean(physical.MaxSpeedMetersPerSecond));
        writer.WriteNumber("maxSprintSpeedMetersPerSecond", Clean(physical.MaxSprintSpeedMetersPerSecond));
        writer.WriteNumber("accelerationMetersPerSecondSquared", Clean(physical.AccelerationMetersPerSecondSquared));
        writer.WriteNumber("brakingMetersPerSecondSquared", Clean(physical.BrakingMetersPerSecondSquared));
        writer.WriteNumber("turnRateRadiansPerSecond", Clean(physical.TurnRateRadiansPerSecond));
        writer.WriteNumber("heightMeters", Clean(physical.HeightMeters));
        writer.WriteNumber("groundTraction", Clean(physical.GroundTraction));
        writer.WriteEndObject();
    }

    private static void WriteContact(Utf8JsonWriter writer, ContactAttributes contact)
    {
        writer.WriteStartObject();
        writer.WriteNumber("strength", Clean(contact.Strength));
        writer.WriteNumber("tackleTechnique", Clean(contact.TackleTechnique));
        writer.WriteNumber("blockTechnique", Clean(contact.BlockTechnique));
        writer.WriteNumber("shedTechnique", Clean(contact.ShedTechnique));
        writer.WriteNumber("balance", Clean(contact.Balance));
        writer.WriteNumber("contactStability", Clean(contact.ContactStability));
        writer.WriteNumber("tackleReachMeters", Clean(contact.TackleReachMeters));
        writer.WriteNumber("grip", Clean(contact.Grip));
        writer.WriteNumber("anticipation", Clean(contact.Anticipation));
        writer.WriteNumber("ballSecurity", Clean(contact.BallSecurity));
        writer.WriteNumber("momentumRetention", Clean(contact.MomentumRetention));
        writer.WriteNumber("collisionRadiusMeters", Clean(contact.CollisionRadiusMeters));
        writer.WriteEndObject();
    }

    private static void WriteCatch(Utf8JsonWriter writer, CatchAttributes catchAttributes)
    {
        writer.WriteStartObject();
        writer.WriteNumber("hands", Clean(catchAttributes.Hands));
        writer.WriteNumber("reachMeters", Clean(catchAttributes.ReachMeters));
        writer.WriteNumber("tracking", Clean(catchAttributes.Tracking));
        writer.WriteEndObject();
    }

    private static void WriteQuarterback(Utf8JsonWriter writer, QuarterbackAttributes quarterback)
    {
        writer.WriteStartObject();
        writer.WriteNumber("maximumThrowMetersPerSecond", Clean(quarterback.MaximumThrowMetersPerSecond));
        writer.WriteNumber("accuracy", Clean(quarterback.Accuracy));
        writer.WriteNumber("releaseSpeed", Clean(quarterback.ReleaseSpeed));
        writer.WriteNumber("footwork", Clean(quarterback.Footwork));
        writer.WriteNumber("mechanics", Clean(quarterback.Mechanics));
        writer.WriteNumber("movingAccuracy", Clean(quarterback.MovingAccuracy));
        writer.WriteNumber("movingStrength", Clean(quarterback.MovingStrength));
        writer.WriteNumber("orientationSensitivity", Clean(quarterback.OrientationSensitivity));
        writer.WriteNumber("anticipation", Clean(quarterback.Anticipation));
        writer.WriteEndObject();
    }

    private static void WriteIntelligence(Utf8JsonWriter writer, PlayerIntelligenceProfile intelligence)
    {
        writer.WriteStartObject();
        writer.WriteNumber("awareness", Clean(intelligence.Awareness));
        writer.WriteNumber("reactionSpeed", Clean(intelligence.ReactionSpeed));
        writer.WriteNumber("riskTolerance", Clean(intelligence.RiskTolerance));
        writer.WriteNumber("vision", Clean(intelligence.Vision));
        writer.WriteNumber("techniqueDiscipline", Clean(intelligence.TechniqueDiscipline));
        writer.WriteEndObject();
    }

    private static void WriteKicker(Utf8JsonWriter writer, KickerAttributes kicker)
    {
        writer.WriteStartObject();
        writer.WriteNumber("legStrength", Clean(kicker.LegStrength));
        writer.WriteNumber("accuracy", Clean(kicker.Accuracy));
        writer.WriteNumber("technique", Clean(kicker.Technique));
        writer.WriteNumber("consistency", Clean(kicker.Consistency));
        writer.WriteEndObject();
    }

    private static float Clean(float value) =>
        value == 0 ? 0 : MathF.Round(value, 3, MidpointRounding.AwayFromZero);

    private sealed class PlayerIdJsonConverter : JsonConverter<PlayerId>
    {
        public override PlayerId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.Number)
            {
                throw new JsonException("TeamCatalog: playerId must be an integer.");
            }

            try
            {
                return new PlayerId(reader.GetInt32());
            }
            catch (ArgumentOutOfRangeException exception)
            {
                throw new JsonException("TeamCatalog: playerId must be a positive integer.", exception);
            }
        }

        public override void Write(Utf8JsonWriter writer, PlayerId value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value.Value);
    }
}

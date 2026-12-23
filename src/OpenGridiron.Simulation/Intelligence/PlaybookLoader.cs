// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Loads the versioned, data-only playbook schema. Loading validates the complete document up front,
/// rejects unknown members and unknown enum names, and never evaluates scripts or performs hidden I/O.
/// </summary>
public static class PlaybookLoader
{
    /// <summary>Schema and canonical-digest format version accepted by this loader.</summary>
    public const string DigestFormatId = "og-playbook-v1";

    /// <summary>Upper bound for an in-memory or on-disk play document.</summary>
    public const int MaximumDocumentBytes = 256 * 1024;

    private const int MaximumSlots = 11;
    private const float MaximumAlignmentX = 60;
    private const float MaximumAlignmentY = 40;
    private const float MinimumDepthMeters = -5;
    private const float MaximumDepthMeters = 40;
    private const int MaximumNameLength = 80;
    private const string DocumentLocation = "play document";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 32
    };

    /// <summary>Parses and validates one play definition from UTF-8 JSON bytes.</summary>
    public static PlayDefinition Load(ReadOnlySpan<byte> utf8Json)
    {
        using JsonDocument document = ParseDocument(utf8Json);
        PlayDefinition definition = ParseDefinition(document.RootElement);
        try
        {
            definition.Validate();
            OffenseCoordination.ValidateHandoffRecipient(definition);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "Playbook: contract validation failed: " + exception.Message, exception);
        }

        return definition;
    }

    /// <summary>
    /// Parses an offense definition and additionally requires exactly one <see cref="PositionRole.Quarterback"/>.
    /// </summary>
    public static PlayDefinition LoadOffense(ReadOnlySpan<byte> utf8Json) =>
        RequireQuarterback(Load(utf8Json), "an offense definition");

    /// <summary>Loads one play definition from the supplied path. The path is the only file-system input.</summary>
    public static PlayDefinition LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Playbook: file was not found.", path);
        }

        return Load(ReadFileBytes(path));
    }

    /// <summary>Loads one offense definition from the supplied path.</summary>
    public static PlayDefinition LoadOffenseFile(string path) =>
        RequireQuarterback(LoadFile(path), "an offense definition");

    /// <summary>
    /// Computes a deterministic SHA-256 digest over the canonical semantic form of a play definition.
    /// Slots and assignments are sorted by slot index, floats use round-trip invariant formatting, and
    /// signed zero is normalized, so equivalent documents produce the same digest.
    /// </summary>
    public static string ComputeDigest(PlayDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Validate();

        var canonical = new StringBuilder();
        Append(canonical, DigestFormatId);
        Append(canonical, string.Create(CultureInfo.InvariantCulture, $"schema={definition.SchemaVersion}"));
        Append(canonical, "id=" + definition.Id);
        Append(canonical, "name=" + definition.Name);
        Append(canonical, "shotgun=" + FormatBoolean(definition.Shotgun));
        if (definition.Kind != PlayKind.Pass)
        {
            // Pass is the schema default; only non-default play kinds participate in the digest so
            // semantically equivalent documents hash identically.
            Append(canonical, "kind=" + definition.Kind);
        }

        if (definition.Concept != PlayConcept.Standard)
        {
            Append(canonical, "concept=" + definition.Concept);
        }

        if (definition.ReadTargetSlot >= 0)
        {
            Append(canonical, FormattableString.Invariant($"readTarget={definition.ReadTargetSlot}"));
        }

        if (definition.Motion is { Count: > 0 } motion)
        {
            foreach (PlayMotion entry in motion.OrderBy(static item => item.Slot))
            {
                Append(
                    canonical,
                    FormattableString.Invariant(
                        $"motion={entry.Slot};x={FormatFloat(entry.AlignmentMeters.X)};y={FormatFloat(entry.AlignmentMeters.Y)};timing={entry.Timing}"));
            }
        }

        if (definition.Shell.HasValue)
        {
            Append(canonical, "shell=" + definition.Shell.Value);
        }

        foreach (PlaySlot slot in definition.Slots.OrderBy(static item => item.Slot))
        {
            Append(
                canonical,
                FormattableString.Invariant(
                    $"slot={slot.Slot};role={slot.Role};x={FormatFloat(slot.AlignmentMeters.X)};y={FormatFloat(slot.AlignmentMeters.Y)};eligible={FormatBoolean(slot.Eligible)}"));
        }

        foreach (PlayAssignment assignment in definition.Assignments.OrderBy(static item => item.Slot))
        {
            Append(
                canonical,
                FormattableString.Invariant(
                    $"assignment={assignment.Slot};kind={assignment.Kind};route={assignment.Route};target={assignment.TargetSlot};zoneX={FormatFloat(assignment.ZoneCenter.X)};zoneY={FormatFloat(assignment.ZoneCenter.Y)};depth={FormatFloat(assignment.DepthMeters)}"));
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    private static JsonDocument ParseDocument(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length > MaximumDocumentBytes)
        {
            throw Error($"Playbook: input exceeds the {MaximumDocumentBytes}-byte limit.");
        }

        ReadOnlySpan<byte> json = utf8Json;
        if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF)
        {
            json = json[3..];
        }

        if (json.Length == 0)
        {
            throw LiteralError("Playbook: JSON is malformed: the document is empty.");
        }

        try
        {
            return JsonDocument.Parse(json.ToArray(), DocumentOptions);
        }
        catch (JsonException exception)
        {
            long line = exception.LineNumber ?? 0;
            long bytePosition = exception.BytePositionInLine ?? 0;
            throw new InvalidDataException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Playbook: JSON is malformed at line {line}, byte {bytePosition}."),
                exception);
        }
    }

    private static PlayDefinition ParseDefinition(JsonElement root)
    {
        RequireObject(root, DocumentLocation);
        EnsureMembers(
            root,
            DocumentLocation,
            ["id", "schemaVersion", "name", "shotgun", "kind", "shell", "concept", "readTargetSlot", "motion", "slots", "assignments"]);

        string id = ReadString(RequiredMember(root, "id", DocumentLocation), DocumentLocation + ".id");
        ValidateId(id);

        int schemaVersion = ReadInt32(
            RequiredMember(root, "schemaVersion", DocumentLocation), DocumentLocation + ".schemaVersion");
        if (schemaVersion != PlayDefinition.CurrentSchemaVersion)
        {
            throw Error(
                $"Playbook: schema version {schemaVersion} is not supported; expected {PlayDefinition.CurrentSchemaVersion}.");
        }

        string name = ReadString(RequiredMember(root, "name", DocumentLocation), DocumentLocation + ".name");
        ValidateName(name);
        bool shotgun = ReadBoolean(
            RequiredMember(root, "shotgun", DocumentLocation), DocumentLocation + ".shotgun");
        PlayKind kind = PlayKind.Pass;
        if (root.TryGetProperty("kind", out JsonElement kindElement))
        {
            string kindText = ReadString(kindElement, DocumentLocation + ".kind");
            if (!Enum.GetNames<PlayKind>().Any(candidate =>
                string.Equals(candidate, kindText, StringComparison.OrdinalIgnoreCase)))
            {
                throw Error($"Playbook: unknown play kind '{kindText}'.");
            }

            kind = Enum.Parse<PlayKind>(kindText, ignoreCase: true);
        }

        CoverageShell? shell = null;
        if (root.TryGetProperty("shell", out JsonElement shellElement))
        {
            shell = ReadEnum<CoverageShell>(shellElement, DocumentLocation + ".shell");
        }

        PlayConcept concept = PlayConcept.Standard;
        if (root.TryGetProperty("concept", out JsonElement conceptElement))
        {
            concept = ReadEnum<PlayConcept>(conceptElement, DocumentLocation + ".concept");
        }

        int readTargetSlot = -1;
        if (root.TryGetProperty("readTargetSlot", out JsonElement readTargetElement))
        {
            readTargetSlot = ReadInt32(readTargetElement, DocumentLocation + ".readTargetSlot");
            if (readTargetSlot is < -1 or > 21)
            {
                throw Error(
                    $"Playbook: '{DocumentLocation}.readTargetSlot' must be between -1 and 21; found {readTargetSlot}.");
            }
        }

        if (concept == PlayConcept.PlayAction && kind != PlayKind.Pass ||
            concept == PlayConcept.Bootleg && kind != PlayKind.Pass ||
            PlayConceptKind(concept) == PlayKind.Run && kind != PlayKind.Run)
        {
            throw Error(
                $"Playbook: concept '{concept}' requires the {PlayConceptKind(concept)} play kind.");
        }

        List<PlaySlot> slots = ParseSlots(
            RequiredMember(root, "slots", DocumentLocation), out HashSet<int> slotIndices);
        List<PlayAssignment> assignments = ParseAssignments(
            RequiredMember(root, "assignments", DocumentLocation), slotIndices);
        IReadOnlyList<PlayMotion>? motion = root.TryGetProperty("motion", out JsonElement motionElement)
            ? ParseMotion(motionElement)
            : null;

        if (readTargetSlot >= 0 && !slotIndices.Contains(readTargetSlot))
        {
            throw Error(
                $"Playbook: '{DocumentLocation}.readTargetSlot' target slot {readTargetSlot} is not defined by any slot.");
        }

        if (concept == PlayConcept.RunPassOption && readTargetSlot < 1)
        {
            throw LiteralError("Playbook: a run-pass option requires a receiver read target slot.");
        }

        if (concept == PlayConcept.RunPassOption)
        {
            PlaySlot? readSlot = slots.Find(slot => slot.Slot == readTargetSlot);
            if (readSlot is not { Eligible: true } ||
                !assignments.Any(assignment =>
                    assignment.Slot == readTargetSlot && assignment.Kind == AssignmentKind.PassRoute))
            {
                throw Error(
                    $"Playbook: '{DocumentLocation}.readTargetSlot' must name an eligible receiver with a PassRoute assignment.");
            }
        }

        PlayDefinition definition = new(
            id,
            schemaVersion,
            name,
            shotgun,
            Array.AsReadOnly(slots.ToArray()),
            Array.AsReadOnly(assignments.ToArray()),
            kind,
            shell,
            concept,
            motion);
        return definition.WithReadTargetSlot(readTargetSlot);
    }

    private static ReadOnlyCollection<PlayMotion> ParseMotion(JsonElement element)
    {
        RequireArray(element, "motion");
        int count = element.GetArrayLength();
        if (count is < 1 or > 1)
        {
            throw Error($"Playbook: 'motion' must contain exactly one pre-snap motion; found {count}.");
        }

        JsonElement item = element[0];
        const string location = "motion[0]";
        RequireObject(item, location);
        EnsureMembers(item, location, ["slot", "alignmentMeters", "timing"]);

        int slot = ReadInt32(RequiredMember(item, "slot", location), location + ".slot");
        if (slot is < 0 or > 21)
        {
            throw Error($"Playbook: '{location}.slot' must be between 0 and 21; found {slot}.");
        }

        Vector2 alignment = ParsePoint(
            RequiredMember(item, "alignmentMeters", location), location + ".alignmentMeters");
        MotionTiming timing = item.TryGetProperty("timing", out JsonElement timingElement)
            ? ReadEnum<MotionTiming>(timingElement, location + ".timing")
            : MotionTiming.Shift;
        return Array.AsReadOnly([new PlayMotion(slot, alignment, timing)]);
    }

    private static PlayKind PlayConceptKind(PlayConcept concept) =>
        concept is PlayConcept.RunPassOption or PlayConcept.Toss or PlayConcept.Draw or PlayConcept.ReadOption or
            PlayConcept.SpeedOption ? PlayKind.Run : PlayKind.Pass;

    private static List<PlaySlot> ParseSlots(JsonElement element, out HashSet<int> slotIndices)
    {
        RequireArray(element, "slots");
        int count = element.GetArrayLength();
        if (count is < 1 or > MaximumSlots)
        {
            throw Error($"Playbook: slots must contain between 1 and {MaximumSlots} entries; found {count}.");
        }

        var slots = new List<PlaySlot>(count);
        slotIndices = new HashSet<int>();
        int quarterbacks = 0;
        for (int i = 0; i < count; i++)
        {
            string location = FormattableString.Invariant($"slots[{i}]");
            JsonElement item = element[i];
            RequireObject(item, location);
            EnsureMembers(item, location, ["slot", "role", "alignmentMeters", "eligible"]);

            int slot = ReadInt32(RequiredMember(item, "slot", location), location + ".slot");
            if (slot is < 0 or > 21)
            {
                throw Error($"Playbook: '{location}.slot' must be between 0 and 21; found {slot}.");
            }

            if (!slotIndices.Add(slot))
            {
                throw Error(
                    $"Playbook: '{location}.slot' duplicates slot {slot}; slot indices must be unique.");
            }

            PositionRole role = ReadEnum<PositionRole>(
                RequiredMember(item, "role", location), location + ".role");
            Vector2 alignment = ParsePoint(
                RequiredMember(item, "alignmentMeters", location), location + ".alignmentMeters");
            bool eligible = ReadBoolean(
                RequiredMember(item, "eligible", location), location + ".eligible");

            if (role == PositionRole.Quarterback)
            {
                quarterbacks++;
            }

            slots.Add(new PlaySlot(slot, role, alignment, eligible));
        }

        if (quarterbacks > 1)
        {
            throw Error(
                $"Playbook: a play definition may have at most one Quarterback; found {quarterbacks}.");
        }

        return slots;
    }

    private static List<PlayAssignment> ParseAssignments(JsonElement element, HashSet<int> slotIndices)
    {
        RequireArray(element, "assignments");
        int count = element.GetArrayLength();
        if (count is < 1 or > MaximumSlots)
        {
            throw Error(
                $"Playbook: assignments must contain between 1 and {MaximumSlots} entries; found {count}.");
        }

        if (count != slotIndices.Count)
        {
            throw Error(
                $"Playbook: assignments must contain exactly one entry per slot; found {count} assignments for {slotIndices.Count} slots.");
        }

        var assignments = new List<PlayAssignment>(count);
        var assigned = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            string location = FormattableString.Invariant($"assignments[{i}]");
            JsonElement item = element[i];
            RequireObject(item, location);
            EnsureMembers(
                item,
                location,
                ["slot", "kind", "route", "targetSlot", "zoneCenter", "depthMeters"]);

            int slot = ReadInt32(RequiredMember(item, "slot", location), location + ".slot");
            if (slot is < 0 or > 21)
            {
                throw Error($"Playbook: '{location}.slot' must be between 0 and 21; found {slot}.");
            }

            if (!slotIndices.Contains(slot))
            {
                throw Error($"Playbook: '{location}.slot' slot {slot} is not defined by any slot.");
            }

            if (!assigned.Add(slot))
            {
                throw Error(
                    $"Playbook: '{location}.slot' assigns slot {slot} more than once; every slot needs exactly one assignment.");
            }

            AssignmentKind kind = ReadEnum<AssignmentKind>(
                RequiredMember(item, "kind", location), location + ".kind");
            RouteKind route = item.TryGetProperty("route", out JsonElement routeElement)
                ? ReadEnum<RouteKind>(routeElement, location + ".route")
                : RouteKind.Slant;
            int targetSlot = item.TryGetProperty("targetSlot", out JsonElement targetElement)
                ? ReadInt32(targetElement, location + ".targetSlot")
                : -1;
            if (targetSlot is < -1 or > 21)
            {
                throw Error(
                    $"Playbook: '{location}.targetSlot' must be between -1 and 21; found {targetSlot}.");
            }

            Vector2 zoneCenter = item.TryGetProperty("zoneCenter", out JsonElement zoneElement)
                ? ParsePoint(zoneElement, location + ".zoneCenter")
                : Vector2.Zero;
            float depthMeters = item.TryGetProperty("depthMeters", out JsonElement depthElement)
                ? ReadBoundedFloat(
                    depthElement, location + ".depthMeters", MinimumDepthMeters, MaximumDepthMeters)
                : 0;

            if (kind == AssignmentKind.Rush && zoneCenter != Vector2.Zero &&
                (zoneCenter.X is < -5f or >= 0f || MathF.Abs(zoneCenter.Y) > 15f))
            {
                throw Error($"Playbook: '{location}.zoneCenter' must mark a rush lane behind the line of scrimmage.");
            }

            if (kind == AssignmentKind.ManCover && targetSlot < 0)
            {
                throw Error(
                    $"Playbook: '{location}' is ManCover and requires a non-negative target slot.");
            }

            if (targetSlot >= 0 && !slotIndices.Contains(targetSlot))
            {
                throw Error(
                    $"Playbook: '{location}.targetSlot' target slot {targetSlot} is not defined by any slot.");
            }

            assignments.Add(new PlayAssignment(slot, kind, route, targetSlot, zoneCenter, depthMeters));
        }

        foreach (int slot in slotIndices)
        {
            if (!assigned.Contains(slot))
            {
                throw Error($"Playbook: slot {slot} has no assignment; every slot needs exactly one.");
            }
        }

        return assignments;
    }

    private static Vector2 ParsePoint(JsonElement element, string location)
    {
        RequireObject(element, location);
        EnsureMembers(element, location, ["x", "y"]);
        float x = ReadBoundedFloat(
            RequiredMember(element, "x", location), location + ".x", -MaximumAlignmentX, MaximumAlignmentX);
        float y = ReadBoundedFloat(
            RequiredMember(element, "y", location), location + ".y", -MaximumAlignmentY, MaximumAlignmentY);
        return new Vector2(x, y);
    }

    private static PlayDefinition RequireQuarterback(PlayDefinition definition, string description)
    {
        int quarterbacks = 0;
        foreach (PlaySlot slot in definition.Slots)
        {
            if (slot.Role == PositionRole.Quarterback)
            {
                quarterbacks++;
            }
        }

        if (quarterbacks != 1)
        {
            throw Error(
                $"Playbook: {description} requires exactly one Quarterback; found {quarterbacks}.");
        }

        return definition;
    }

    private static void ValidateId(string id)
    {
        bool valid = id.Length is >= 1 and <= 64
            && IsLowerAlphaNumeric(id[0])
            && IsLowerAlphaNumeric(id[^1]);
        if (valid)
        {
            foreach (char character in id)
            {
                if (!IsLowerAlphaNumeric(character) && character != '-')
                {
                    valid = false;
                    break;
                }
            }
        }

        if (!valid)
        {
            throw LiteralError(
                "Playbook: id must be a slug of 1-64 lowercase letters, digits or hyphens "
                + "with no leading or trailing hyphen.");
        }
    }

    private static bool IsLowerAlphaNumeric(char character) =>
        character is >= 'a' and <= 'z' or >= '0' and <= '9';

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)
            || name.Length > MaximumNameLength
            || name.Trim().Length != name.Length)
        {
            throw Error(
                $"Playbook: name must be 1-{MaximumNameLength} characters without leading or trailing whitespace.");
        }

        foreach (char character in name)
        {
            if (char.IsControl(character))
            {
                throw LiteralError("Playbook: name must not contain control characters.");
            }
        }
    }

    private static JsonElement RequiredMember(JsonElement parent, string name, string location)
    {
        if (!parent.TryGetProperty(name, out JsonElement value))
        {
            throw Error($"Playbook: '{location}' is missing required member '{name}'.");
        }

        return value;
    }

    private static void EnsureMembers(JsonElement element, string location, ReadOnlySpan<string> allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw Error($"Playbook: '{location}' has duplicate member '{property.Name}'.");
            }

            if (allowed.IndexOf(property.Name) < 0)
            {
                throw Error($"Playbook: '{location}' has unknown member '{property.Name}'.");
            }
        }
    }

    private static void RequireObject(JsonElement element, string location)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Error($"Playbook: '{location}' must be a JSON object.");
        }
    }

    private static void RequireArray(JsonElement element, string location)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Error($"Playbook: '{location}' must be a JSON array.");
        }
    }

    private static string ReadString(JsonElement element, string location)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw Error($"Playbook: '{location}' must be a string.");
        }

        return element.GetString()!;
    }

    private static int ReadInt32(JsonElement element, string location)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int value))
        {
            throw Error($"Playbook: '{location}' must be a 32-bit integer.");
        }

        return value;
    }

    private static bool ReadBoolean(JsonElement element, string location)
    {
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Error($"Playbook: '{location}' must be a boolean.")
        };
    }

    private static float ReadBoundedFloat(JsonElement element, string location, float minimum, float maximum)
    {
        if (element.ValueKind != JsonValueKind.Number
            || !element.TryGetDouble(out double value)
            || !double.IsFinite(value))
        {
            throw Error($"Playbook: '{location}' must be a finite number.");
        }

        float result = (float)value;
        if (!float.IsFinite(result))
        {
            throw Error($"Playbook: '{location}' must be a finite number.");
        }

        if (result < minimum || result > maximum)
        {
            throw Error(
                $"Playbook: '{location}' must be between {minimum} and {maximum}; found {result}.");
        }

        return result;
    }

    private static TEnum ReadEnum<TEnum>(JsonElement element, string location)
        where TEnum : struct, Enum
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw Error($"Playbook: '{location}' must be a string enum name.");
        }

        string text = element.GetString()!;
        string[] names = Enum.GetNames<TEnum>();
        if (Array.IndexOf(names, text) < 0)
        {
            throw Error(
                $"Playbook: '{location}' value '{text}' is not a valid {typeof(TEnum).Name}; expected one of: {string.Join(", ", names)}.");
        }

        return Enum.Parse<TEnum>(text);
    }

    private static byte[] ReadFileBytes(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = stream.Length;
            if (length > MaximumDocumentBytes)
            {
                throw Error($"Playbook: file exceeds the {MaximumDocumentBytes}-byte limit.");
            }

            if (length == 0)
            {
                throw LiteralError("Playbook: JSON is malformed: the document is empty.");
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
                throw LiteralError("Playbook: file could not be read completely.");
            }

            return bytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new InvalidDataException("Playbook: file could not be read.", exception);
        }
    }

    private static string FormatFloat(float value)
    {
        float normalized = value == 0 ? 0 : value;
        return normalized.ToString("R", CultureInfo.InvariantCulture);
    }

    private static string FormatBoolean(bool value) => value ? "true" : "false";

    private static void Append(StringBuilder builder, string line) => builder.Append(line).Append('\n');

    private static InvalidDataException LiteralError(string message) => new(message);

    private static InvalidDataException Error(FormattableString message) =>
        new(message.ToString(CultureInfo.InvariantCulture));
}

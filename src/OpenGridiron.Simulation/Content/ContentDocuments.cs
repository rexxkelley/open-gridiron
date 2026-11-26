// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenGridiron.Simulation.Content;

/// <summary>Manifest document for gameplay content schema version 1.</summary>
internal sealed class ManifestDocument
{
    [JsonRequired, JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; }

    [JsonRequired, JsonPropertyName("packId")]
    public string PackId { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("revision")]
    public int Revision { get; init; }

    [JsonRequired, JsonPropertyName("rulesId")]
    public string RulesId { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("tickRateHz")]
    public int TickRateHz { get; init; }

    [JsonRequired, JsonPropertyName("units")]
    public UnitDocument Units { get; init; } = new();

    [JsonRequired, JsonPropertyName("teams")]
    public List<TeamDocument> Teams { get; init; } = [];

    [JsonRequired, JsonPropertyName("resources")]
    public List<ResourceDocument> Resources { get; init; } = [];
}

internal sealed class UnitDocument
{
    [JsonRequired, JsonPropertyName("length")]
    public string Length { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("mass")]
    public string Mass { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("angle")]
    public string Angle { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("time")]
    public string Time { get; init; } = string.Empty;
}

internal sealed class TeamDocument
{
    [JsonRequired, JsonPropertyName("teamId")]
    public string TeamId { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("displayName")]
    public string DisplayName { get; init; } = string.Empty;
}

internal sealed class ResourceDocument
{
    [JsonRequired, JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("path")]
    public string Path { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;
}

/// <summary>Field resource schema version 1, all distances in meters.</summary>
internal sealed class FieldDocument
{
    [JsonRequired, JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; }

    [JsonRequired, JsonPropertyName("goalLineDistanceMeters")]
    public double GoalLineDistanceMeters { get; init; }

    [JsonRequired, JsonPropertyName("endZoneDepthMeters")]
    public double EndZoneDepthMeters { get; init; }

    [JsonRequired, JsonPropertyName("widthMeters")]
    public double WidthMeters { get; init; }
}

/// <summary>Player resource schema version 1, all measurements in SI units.</summary>
internal sealed class PlayersDocument
{
    [JsonRequired, JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; }

    [JsonRequired, JsonPropertyName("players")]
    public List<PlayerDocument> Players { get; init; } = [];
}

internal sealed class PlayerDocument
{
    [JsonRequired, JsonPropertyName("playerId")]
    public string PlayerId { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("displayName")]
    public string DisplayName { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("teamId")]
    public string TeamId { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("position")]
    public string Position { get; init; } = string.Empty;

    [JsonRequired, JsonPropertyName("alignment")]
    public AlignmentDocument Alignment { get; init; } = new();

    [JsonRequired, JsonPropertyName("physical")]
    public PhysicalDocument Physical { get; init; } = new();
}

internal sealed class AlignmentDocument
{
    [JsonRequired, JsonPropertyName("xMeters")]
    public double XMeters { get; init; }

    [JsonRequired, JsonPropertyName("yMeters")]
    public double YMeters { get; init; }

    [JsonRequired, JsonPropertyName("headingRadians")]
    public double HeadingRadians { get; init; }
}

internal sealed class PhysicalDocument
{
    [JsonRequired, JsonPropertyName("massKilograms")]
    public double MassKilograms { get; init; }

    [JsonRequired, JsonPropertyName("maxSpeedMetersPerSecond")]
    public double MaxSpeedMetersPerSecond { get; init; }

    [JsonRequired, JsonPropertyName("maxSprintSpeedMetersPerSecond")]
    public double MaxSprintSpeedMetersPerSecond { get; init; }

    [JsonRequired, JsonPropertyName("accelerationMetersPerSecondSquared")]
    public double AccelerationMetersPerSecondSquared { get; init; }

    [JsonRequired, JsonPropertyName("brakingMetersPerSecondSquared")]
    public double BrakingMetersPerSecondSquared { get; init; }

    [JsonRequired, JsonPropertyName("turnRateRadiansPerSecond")]
    public double TurnRateRadiansPerSecond { get; init; }
}

/// <summary>Strict JSON settings shared by every content document.</summary>
internal static class ContentJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowTrailingCommas = false,
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        MaxDepth = 32
    };

    internal static T? Deserialize<T>(byte[] bytes, string location, ICollection<ContentDiagnostic> diagnostics)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ReadOnlySpan<byte> utf8 = bytes;
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            utf8 = utf8[3..];
        }

        try
        {
            if (HasDuplicatePropertyNames(utf8))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.MalformedJson,
                    location,
                    "Duplicate JSON property names are not allowed."));
                return null;
            }

            T? value = JsonSerializer.Deserialize<T>(utf8, Options);
            if (value is null)
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentDiagnosticCodes.InvalidValue, location, "The document must be a JSON object."));
            }

            return value;
        }
        catch (JsonException exception)
        {
            long line = exception.LineNumber ?? 0;
            long bytePosition = exception.BytePositionInLine ?? 0;
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.MalformedJson,
                location,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"JSON does not match the versioned schema at line {line}, byte {bytePosition}.")));
            return null;
        }
        catch (NotSupportedException)
        {
            diagnostics.Add(new ContentDiagnostic(
                ContentDiagnosticCodes.InvalidValue, location, "The document uses an unsupported JSON value."));
            return null;
        }
    }

    private static bool HasDuplicatePropertyNames(ReadOnlySpan<byte> utf8)
    {
        var scopes = new Stack<HashSet<string>>();
        var reader = new Utf8JsonReader(
            utf8,
            new JsonReaderOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32
            });
        try
        {
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        scopes.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        scopes.Pop();
                        break;
                    case JsonTokenType.PropertyName:
                        string propertyName = reader.GetString()!;
                        if (!scopes.Peek().Add(propertyName))
                        {
                            return true;
                        }

                        break;
                    default:
                        break;
                }
            }
        }
        catch (JsonException)
        {
            // Malformed input is reported by the serializer path with its position.
            return false;
        }

        return false;
    }
}

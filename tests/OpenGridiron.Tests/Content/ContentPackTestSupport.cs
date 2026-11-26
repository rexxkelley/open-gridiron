// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Simulation.Content;
using Xunit;

namespace OpenGridiron.Tests.Content;

/// <summary>Locates the checked-in base pack and builds mutated temporary copies for negative tests.</summary>
internal static class ContentPackTestSupport
{
    private const string FieldFileName = "field-v1.json";
    private const string PlayersFileName = "players-v1.json";

    internal static string RepositoryRoot { get; } = FindRepositoryRoot();

    internal static string BasePackDirectory => Path.Combine(RepositoryRoot, "content", "base");

    internal static string SchemaDirectory => Path.Combine(RepositoryRoot, "content", "schemas");

    internal static ContentLoadResult LoadBase() => ContentPackLoader.Load(BasePackDirectory);

    internal static ResolvedContentPack LoadBaseOrFail()
    {
        ContentLoadResult result = LoadBase();
        Assert.True(
            result.IsValid,
            "Base pack failed: " + string.Join("; ", result.Diagnostics.Select(static item => item.ToString())));
        return result.Pack!;
    }

    internal static TempPack Create(
        Action<JsonObject>? mutateManifest = null,
        Action<JsonObject>? mutateField = null,
        Action<JsonObject>? mutatePlayers = null,
        Func<string, string>? rewritePlayersText = null,
        bool recomputeHashes = true)
    {
        string fieldText = ReadBaseText(FieldFileName);
        string playersText = ReadBaseText(PlayersFileName);
        if (mutateField is not null)
        {
            JsonObject field = ParseObject(fieldText);
            mutateField(field);
            fieldText = field.ToJsonString(JsonOptions);
        }

        if (mutatePlayers is not null)
        {
            JsonObject players = ParseObject(playersText);
            mutatePlayers(players);
            playersText = players.ToJsonString(JsonOptions);
        }

        if (rewritePlayersText is not null)
        {
            playersText = rewritePlayersText(playersText);
        }

        JsonObject manifest = ParseObject(ReadBaseText(ContentPackLoader.ManifestFileName));
        mutateManifest?.Invoke(manifest);
        return WritePack(
            recomputeHashes ? SetResourceHashes(manifest, fieldText, playersText) : manifest,
            fieldText,
            playersText);
    }

    internal static TempPack CreateWithManifestText(string manifestText) =>
        WritePackText(manifestText, ReadBaseText(FieldFileName), ReadBaseText(PlayersFileName));

    internal static TempPack CopyOfBase()
    {
        string directory = NewDirectory();
        foreach (string file in Directory.EnumerateFiles(BasePackDirectory, "*.json"))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }

        return new TempPack(directory);
    }

    internal static string ReplaceFirstNumber(string json, string propertyName, string replacement)
    {
        string marker = $"\"{propertyName}\":";
        int propertyIndex = json.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(propertyIndex >= 0, $"Property {propertyName} was not found.");
        int valueStart = propertyIndex + marker.Length;
        while (valueStart < json.Length && char.IsWhiteSpace(json[valueStart]))
        {
            valueStart++;
        }

        int valueEnd = valueStart;
        while (valueEnd < json.Length && json[valueEnd] is not (',' or '}' or ']'))
        {
            valueEnd++;
        }

        return string.Concat(json.AsSpan(0, valueStart), replacement, json.AsSpan(valueEnd));
    }

    internal static void AssertRejected(ContentLoadResult result, string expectedCode)
    {
        Assert.False(result.IsValid);
        Assert.Null(result.Pack);
        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, static diagnostic =>
        {
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Location));
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
        });
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == expectedCode);
    }

    private static TempPack WritePack(JsonObject manifest, string fieldText, string playersText) =>
        WritePackText(manifest.ToJsonString(JsonOptions), fieldText, playersText);

    private static TempPack WritePackText(string manifestText, string fieldText, string playersText)
    {
        string directory = NewDirectory();
        WriteText(Path.Combine(directory, ContentPackLoader.ManifestFileName), manifestText);
        WriteText(Path.Combine(directory, FieldFileName), fieldText);
        WriteText(Path.Combine(directory, PlayersFileName), playersText);
        return new TempPack(directory);
    }

    private static JsonObject SetResourceHashes(JsonObject manifest, string fieldText, string playersText)
    {
        string fieldHash = Hash(fieldText);
        string playersHash = Hash(playersText);
        foreach (JsonNode? node in manifest["resources"]!.AsArray())
        {
            if (node is not JsonObject resource)
            {
                continue;
            }

            string path = resource["path"]!.GetValue<string>();
            if (path == FieldFileName)
            {
                resource["sha256"] = fieldHash;
            }
            else if (path == PlayersFileName)
            {
                resource["sha256"] = playersHash;
            }
        }

        return manifest;
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string ReadBaseText(string fileName) =>
        File.ReadAllText(Path.Combine(BasePackDirectory, fileName), Encoding.UTF8);

    private static JsonObject ParseObject(string text) =>
        JsonNode.Parse(text, documentOptions: default, nodeOptions: default)!.AsObject();

    private static void WriteText(string path, string text) =>
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    private static string NewDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(), "opengridiron-content-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("The test output directory is not inside the OpenGridiron repository.");
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };
}

/// <summary>A disposable temporary pack directory.</summary>
internal sealed class TempPack : IDisposable
{
    internal TempPack(string directory)
    {
        Directory = directory;
    }

    internal string Directory { get; }

    internal ContentLoadResult Load() => ContentPackLoader.Load(Directory);

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Test cleanup is best effort; the temporary directory is outside the repository.
        }
    }
}

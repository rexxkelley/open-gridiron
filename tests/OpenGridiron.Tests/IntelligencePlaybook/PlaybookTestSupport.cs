// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlaybook;

/// <summary>Locates the checked-in playbook fixtures and builds mutated documents for negative tests.</summary>
internal static class PlaybookTestSupport
{
    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions CompactOptions = new() { WriteIndented = false };

    internal static string RepositoryRoot { get; } = FindRepositoryRoot();

    internal static string PlaysDirectory => Path.Combine(RepositoryRoot, "content", "base", "plays");

    internal static string InvalidDirectory => Path.Combine(PlaysDirectory, "invalid");

    internal static byte[] ReadBytes(string fileName) =>
        File.ReadAllBytes(Path.Combine(PlaysDirectory, fileName));

    internal static string ReadText(string fileName) =>
        File.ReadAllText(Path.Combine(PlaysDirectory, fileName), Encoding.UTF8);

    internal static PlayDefinition Load(string fileName) => PlaybookLoader.Load(ReadBytes(fileName));

    internal static PlayDefinition LoadText(string json) =>
        PlaybookLoader.Load(Encoding.UTF8.GetBytes(json));

    internal static string Digest(PlayDefinition definition) => PlaybookLoader.ComputeDigest(definition);

    internal static JsonObject ParseObject(string json) => JsonNode.Parse(json)!.AsObject();

    internal static string Serialize(JsonObject document, bool indented = true) =>
        document.ToJsonString(indented ? IndentedOptions : CompactOptions);

    internal static string Mutate(string fileName, Action<JsonObject> mutate)
    {
        JsonObject document = ParseObject(ReadText(fileName));
        mutate(document);
        return Serialize(document);
    }

    internal static JsonObject AssignmentForSlot(JsonObject document, int slot) =>
        document["assignments"]!.AsArray()
            .Select(static node => node!.AsObject())
            .Single(assignment => assignment["slot"]!.GetValue<int>() == slot);

    internal static InvalidDataException AssertRejected(string json)
    {
        var exception = Assert.Throws<InvalidDataException>(() => LoadText(json));
        Assert.StartsWith("Playbook: ", exception.Message);
        return exception;
    }

    internal static InvalidDataException AssertFixtureRejected(string fileName)
    {
        var exception = Assert.Throws<InvalidDataException>(() => PlaybookLoader.Load(ReadBytes(fileName)));
        Assert.StartsWith("Playbook: ", exception.Message);
        return exception;
    }

    internal static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Expected fixture text '{oldValue}' was not found.");
        return string.Concat(text.AsSpan(0, index), newValue, text.AsSpan(index + oldValue.Length));
    }

    internal static string CreateTempFile(byte[] bytes)
    {
        string directory = Path.Combine(Path.GetTempPath(), "opengridiron-playbook-tests");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    internal static void DeleteTempFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Test cleanup is best effort; the temporary file is outside the repository.
        }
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
}

// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using OpenGridiron.Simulation.Content;
using Xunit;

namespace OpenGridiron.Tests.Content;

public sealed class ContentPackValidationTests
{
    [Fact]
    public void ManifestSchemaVersionMismatch_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["schemaVersion"] = 2);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.UnsupportedSchema);
    }

    [Fact]
    public void FieldSchemaVersionMismatch_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateField: static field => field["schemaVersion"] = 2);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.UnsupportedSchema);
    }

    [Fact]
    public void PlayerSchemaVersionMismatch_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutatePlayers: static players => players["schemaVersion"] = 2);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.UnsupportedSchema);
    }

    [Fact]
    public void DuplicateTeamId_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["teams"]![1]!["teamId"] = "og.base.iron");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.DuplicateId);
    }

    [Fact]
    public void DuplicatePlayerId_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutatePlayers: static players => players["players"]![1]!["playerId"] = "og.base.iron.ol.lt");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.DuplicateId);
    }

    [Fact]
    public void UnresolvedTeamReference_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutatePlayers: static players => players["players"]![0]!["teamId"] = "og.base.unknown");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.UnresolvedReference);
    }

    [Fact]
    public void IncompatibleUnits_AreRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["units"]!["length"] = "foot");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.UnitMismatch);
    }

    [Fact]
    public void UnknownManifestMember_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["unexpected"] = true);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.MalformedJson);
    }

    [Fact]
    public void MissingRequiredManifestValue_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest.Remove("rulesId"));

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.MalformedJson);
    }

    [Fact]
    public void MissingRequiredPlayerValue_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutatePlayers: static players => players["players"]![0]!.AsObject().Remove("physical"));

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.MalformedJson);
    }

    [Fact]
    public void DuplicateResourceKind_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["resources"]!.AsArray().Add(
                new JsonObject
                {
                    ["kind"] = "players",
                    ["path"] = "players-v1.json",
                    ["sha256"] = new string('0', 64)
                }));

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.DuplicateResource);
    }

    [Fact]
    public void MissingResourceFile_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["resources"]![0]!["path"] = "missing-v1.json");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.ResourceMissing);
    }

    [Fact]
    public void ResourceHashMismatch_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["resources"]![1]!["sha256"] = new string('0', 64),
            recomputeHashes: false);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.ResourceHashMismatch);
    }

    [Fact]
    public void MissingResourceDeclaration_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["resources"]!.AsArray().RemoveAt(1));

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.ResourceMissing);
    }

    [Theory]
    [InlineData("../players-v1.json")]
    [InlineData("/players-v1.json")]
    [InlineData("dir\\players-v1.json")]
    [InlineData("C:/players-v1.json")]
    [InlineData("./players-v1.json")]
    [InlineData("nested//players-v1.json")]
    [InlineData("players-v1.JSON")]
    [InlineData("players-v1.txt")]
    public void UnsafeResourcePath_IsRejected(string path)
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: manifest => manifest["resources"]![0]!["path"] = path);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.UnsafePath);
    }

    [Fact]
    public void NonFiniteMeasurement_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            rewritePlayersText: static text => ContentPackTestSupport.ReplaceFirstNumber(text, "massKilograms", "1e999"));

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.NonFinite);
    }

    [Fact]
    public void OutOfRangeMeasurement_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutatePlayers: static players => players["players"]![0]!["physical"]!["massKilograms"] = 500);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.OutOfBounds);
    }

    [Fact]
    public void OutOfRangeField_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateField: static field => field["widthMeters"] = 200);

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.OutOfBounds);
    }

    [Fact]
    public void EmptyPlayerList_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutatePlayers: static players => players["players"] = new JsonArray());

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.OutOfBounds);
    }

    [Fact]
    public void DuplicateJsonProperty_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.CreateWithManifestText(
            "{\"schemaVersion\": 1, \"schemaVersion\": 1}");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.MalformedJson);
    }

    [Fact]
    public void MalformedManifestJson_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.CreateWithManifestText("{ \"schemaVersion\": 1,");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.MalformedJson);
    }

    [Fact]
    public void MalformedPlayersJson_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create(rewritePlayersText: static _ => "{");

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.MalformedJson);
    }

    [Fact]
    public void OversizedManifest_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.CreateWithManifestText(
            new string(' ', ContentLimits.MaximumManifestBytes + 1));

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.ManifestTooLarge);
    }

    [Fact]
    public void MissingManifest_IsRejected()
    {
        using TempPack pack = ContentPackTestSupport.Create();
        File.Delete(Path.Combine(pack.Directory, ContentPackLoader.ManifestFileName));

        ContentPackTestSupport.AssertRejected(pack.Load(), ContentDiagnosticCodes.ManifestMissing);
    }

    [Fact]
    public void MissingPackDirectory_IsRejected()
    {
        ContentLoadResult result = ContentPackLoader.Load(
            Path.Combine(Path.GetTempPath(), "opengridiron-content-tests", Guid.NewGuid().ToString("N")));

        ContentPackTestSupport.AssertRejected(result, ContentDiagnosticCodes.PackNotFound);
    }

    [Fact]
    public void RejectedPack_ReturnsStableOrderedDiagnostics()
    {
        using TempPack pack = ContentPackTestSupport.Create(
            mutateManifest: static manifest =>
            {
                manifest["units"]!["length"] = "foot";
                manifest["units"]!["mass"] = "pound";
            });

        ContentLoadResult first = pack.Load();
        ContentLoadResult second = pack.Load();

        Assert.False(first.IsValid);
        Assert.Equal(first.Diagnostics, second.Diagnostics);
        string[] codes = first.Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray();
        Assert.Equal(codes.OrderBy(static code => code, StringComparer.Ordinal).ToArray(), codes);
    }
}

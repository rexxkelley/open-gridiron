// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlaybook;

public sealed class PlaybookDigestTests
{
    private const string SlantsFile = "shotgun-slants.offense.json";
    private const string VerticalsFile = "shotgun-verticals.offense.json";
    private const string Cover1File = "cover1.defense.json";
    private const string Cover2File = "cover2.defense.json";
    private const string Cover3File = "cover3.defense.json";

    [Theory]
    [InlineData(SlantsFile, "04bf3901a21a396f8348393cec1228af89078dc73ec7a74ac3149d2525ec0b02")]
    [InlineData(VerticalsFile, "ad340376a59d1d2812ba8c6f68f51aeaac4bcc7a0dd3ab840869ae056abcfb72")]
    [InlineData(Cover1File, "cdc2db6e07ccf1c046fb6eb0e1081346cdb49cbd237fcc665cb5f8ff52aa59c7")]
    [InlineData(Cover2File, "a2afd475b2a6c6e4e56762d1e68028f76235ed08eda4d067b5dbbd55298c129c")]
    [InlineData(Cover3File, "8fac200926ae7644e4a304af00c36df862ab2a59eaf34ed7ea922310e0bf920e")]
    public void FixtureDigest_MatchesDocumentedValue(string fileName, string expectedDigest)
    {
        PlayDefinition definition = PlaybookTestSupport.Load(fileName);

        Assert.Equal(expectedDigest, PlaybookTestSupport.Digest(definition));
    }

    [Theory]
    [InlineData(SlantsFile)]
    [InlineData(VerticalsFile)]
    [InlineData(Cover1File)]
    [InlineData(Cover2File)]
    [InlineData(Cover3File)]
    public void Digest_IsStableAcrossReload(string fileName)
    {
        string first = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(fileName));
        string second = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(fileName));

        Assert.Equal(first, second);
        Assert.Equal(64, first.Length);
        Assert.All(first, static character => Assert.True(char.IsAsciiHexDigitLower(character)));
    }

    [Theory]
    [InlineData(SlantsFile)]
    [InlineData(VerticalsFile)]
    [InlineData(Cover1File)]
    [InlineData(Cover2File)]
    [InlineData(Cover3File)]
    public void ReorderedEquivalentDocument_HasSameDigest(string fileName)
    {
        string originalText = PlaybookTestSupport.ReadText(fileName);
        JsonObject document = PlaybookTestSupport.ParseObject(originalText);
        ReverseArray(document, "slots");
        ReverseArray(document, "assignments");
        string rewritten = PlaybookTestSupport.Serialize(document, indented: false);

        Assert.NotEqual(originalText, rewritten);
        Assert.Equal(
            PlaybookTestSupport.Digest(PlaybookTestSupport.Load(fileName)),
            PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(rewritten)));
    }

    [Fact]
    public void AssignmentRouteChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(SlantsFile));
        string mutated = PlaybookTestSupport.Mutate(SlantsFile, static document =>
        {
            JsonObject assignment = PlaybookTestSupport.AssignmentForSlot(document, 2);
            assignment["route"] = "Dig";
        });

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void AssignmentDepthChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(SlantsFile));
        string mutated = PlaybookTestSupport.Mutate(SlantsFile, static document =>
        {
            JsonObject assignment = PlaybookTestSupport.AssignmentForSlot(document, 0);
            assignment["depthMeters"] = 1.5;
        });

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void ManCoverTargetChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(Cover1File));
        string mutated = PlaybookTestSupport.Mutate(Cover1File, static document =>
        {
            JsonObject assignment = PlaybookTestSupport.AssignmentForSlot(document, 4);
            assignment["targetSlot"] = 5;
        });

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void ZoneCenterChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(Cover2File));
        string mutated = PlaybookTestSupport.Mutate(Cover2File, static document =>
        {
            JsonObject assignment = PlaybookTestSupport.AssignmentForSlot(document, 4);
            assignment["zoneCenter"]!["x"] = 7;
        });

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void AlignmentChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(SlantsFile));
        string mutated = PlaybookTestSupport.Mutate(SlantsFile, static document =>
        {
            document["slots"]![0]!["alignmentMeters"]!["x"] = -6.5;
        });

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void AssignmentKindChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(Cover1File));
        string mutated = PlaybookTestSupport.Mutate(Cover1File, static document =>
        {
            JsonObject assignment = PlaybookTestSupport.AssignmentForSlot(document, 0);
            assignment["kind"] = "Contain";
        });

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void MetadataChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(SlantsFile));
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["shotgun"] = false);

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void ChangingAnyAssignmentDepth_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(Cover3File));
        JsonObject source = PlaybookTestSupport.ParseObject(PlaybookTestSupport.ReadText(Cover3File));
        int assignmentCount = source["assignments"]!.AsArray().Count;

        for (int index = 0; index < assignmentCount; index++)
        {
            var copy = (JsonObject)source.DeepClone();
            copy["assignments"]![index]!["depthMeters"] = 1.25;
            string mutated = PlaybookTestSupport.Serialize(copy);

            Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
        }
    }

    private static void ReverseArray(JsonObject document, string propertyName)
    {
        JsonArray array = document[propertyName]!.AsArray();
        JsonNode?[] reversed = array.Reverse().Select(static node => node?.DeepClone()).ToArray();
        array.Clear();
        foreach (JsonNode? node in reversed)
        {
            array.Add(node);
        }
    }
}

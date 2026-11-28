// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlaybook;

public sealed class PlaybookDigestTests
{
    private const string SlantsFile = "shotgun-slants.offense.json";
    private const string LevelsFile = "shotgun-levels.offense.json";
    private const string MeshFile = "shotgun-mesh.offense.json";
    private const string VerticalsFile = "shotgun-verticals.offense.json";
    private const string DrawFile = "shotgun-qb-draw.offense.json";
    private const string SweepFile = "shotgun-qb-sweep.offense.json";
    private const string InsideZoneFile = "shotgun-inside-zone.offense.json";
    private const string OutsideZoneFile = "shotgun-outside-zone.offense.json";
    private const string Cover1File = "cover1.defense.json";
    private const string Cover2File = "cover2.defense.json";
    private const string Cover3File = "cover3.defense.json";
    private const string Cover1BlitzFile = "cover1-blitz.defense.json";
    private const string Cover3BlitzFile = "cover3-blitz.defense.json";
    private const string PlayActionFile = "singleback-play-action.offense.json";
    private const string BootFile = "pistol-boot-flood.offense.json";
    private const string RpoFile = "shotgun-bubble-rpo.offense.json";
    private const string JetMotionFile = "shotgun-jet-motion.offense.json";

    public static TheoryData<string> AllFixtures =>
    [
        SlantsFile,
        LevelsFile,
        MeshFile,
        VerticalsFile,
        DrawFile,
        SweepFile,
        InsideZoneFile,
        OutsideZoneFile,
        PlayActionFile,
        BootFile,
        RpoFile,
        JetMotionFile,
        Cover1File,
        Cover2File,
        Cover3File,
        Cover1BlitzFile,
        Cover3BlitzFile
    ];

    [Theory]
    [InlineData(SlantsFile, "9734e325c23135a48d531a59e497cf19165f09cb77770aae0bd27eb07e8b8309")]
    [InlineData(LevelsFile, "514f9d77093a23573f81872e851f01ecf5d1826fab90260286c46fd3a5910fa2")]
    [InlineData(MeshFile, "6937cb5def05cfe0d10cf7e1e55c52c7475c7b4d584b411ce2096a6c37cbb548")]
    [InlineData(VerticalsFile, "ccb37fcd9bf296c5facef43d7e89e6ebf689ef52169596b908cf3b544d56e256")]
    [InlineData(DrawFile, "88b8272eec3f4fd37276d78a8abc0d000cde5fc42a6c5cef72845f0ec75c6c96")]
    [InlineData(SweepFile, "9f0865a193b8623a2c3fab63a514009326956a7bf3def8ab079cee8a1cce9950")]
    [InlineData(InsideZoneFile, "a64cf4d5357e10d8f074dbeb4f2bdd33cafe49f22898470233526a8e65870818")]
    [InlineData(OutsideZoneFile, "ad81b801f6731030571c29861029ea76c32df291a2ca57383b36b71725147019")]
    [InlineData(PlayActionFile, "a9e790e110fa9d839e6cb6f5d5fba89357bfec48be6daf24f2b46257a6b8b2ef")]
    [InlineData(BootFile, "d58e2d857e56c2586aec8ead258d718f323afde3bca507b2133023bb7795544c")]
    [InlineData(RpoFile, "f4bc96583083589364c5d1c41629273fb258194c12e5247109fa438241315fcd")]
    [InlineData(JetMotionFile, "d0b6c8e51fb0fbedac49a2d177d772f2caca47bfd9435bb3f0f9dba1f279f020")]
    [InlineData(Cover1File, "ed70554528bb00c1519e6d04c94f4118cb4c557b2697e1f8fdbf38f2d4cb9778")]
    [InlineData(Cover2File, "474a27b067f7bc1e5bf6ccce5923ad63990ea6428f77a191e25709ca987cb8d3")]
    [InlineData(Cover3File, "10594e69a2c36982537eae8d382da644cbbbecc3a4be81a573c5b66cde79243d")]
    [InlineData(Cover1BlitzFile, "ad73f26cace9945aa5e66574fb19b0f56859f42892e797cf33e5410aba07428f")]
    [InlineData(Cover3BlitzFile, "b175457f9bba3d99c427353f67247616d41e25a26b70eff01d813c6b5276b16a")]
    public void FixtureDigest_MatchesDocumentedValue(string fileName, string expectedDigest)
    {
        PlayDefinition definition = PlaybookTestSupport.Load(fileName);

        Assert.Equal(expectedDigest, PlaybookTestSupport.Digest(definition));
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void Digest_IsStableAcrossReload(string fileName)
    {
        string first = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(fileName));
        string second = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(fileName));

        Assert.Equal(first, second);
        Assert.Equal(64, first.Length);
        Assert.All(first, static character => Assert.True(char.IsAsciiHexDigitLower(character)));
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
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
    public void ShellChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(Cover3File));
        string mutated = PlaybookTestSupport.Mutate(
            Cover3File, static document => document["shell"] = "Man");

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void ConceptChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(PlayActionFile));
        string mutated = PlaybookTestSupport.Mutate(
            PlayActionFile, static document => document.Remove("concept"));

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void MotionDestinationChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(JetMotionFile));
        string mutated = PlaybookTestSupport.Mutate(
            JetMotionFile, static document => document["motion"]![0]!["alignmentMeters"]!["y"] = 2.5);

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void MotionTimingChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(JetMotionFile));
        string mutated = PlaybookTestSupport.Mutate(
            JetMotionFile, static document => document["motion"]![0]!["timing"] = "AtSnap");

        Assert.NotEqual(baseline, PlaybookTestSupport.Digest(PlaybookTestSupport.LoadText(mutated)));
    }

    [Fact]
    public void ReadTargetChange_ChangesDigest()
    {
        string baseline = PlaybookTestSupport.Digest(PlaybookTestSupport.Load(RpoFile));
        string mutated = PlaybookTestSupport.Mutate(
            RpoFile, static document => document["readTargetSlot"] = 2);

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

// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlaybook;

public sealed class PlaybookLoaderTests
{
    private const string SlantsFile = "shotgun-slants.offense.json";
    private const string VerticalsFile = "shotgun-verticals.offense.json";
    private const string Cover1File = "cover1.defense.json";
    private const string Cover2File = "cover2.defense.json";
    private const string Cover3File = "cover3.defense.json";

    [Theory]
    [InlineData(SlantsFile, true)]
    [InlineData(VerticalsFile, true)]
    [InlineData("shotgun-levels.offense.json", true)]
    [InlineData("shotgun-mesh.offense.json", true)]
    [InlineData("shotgun-qb-draw.offense.json", true)]
    [InlineData("shotgun-qb-sweep.offense.json", true)]
    [InlineData("shotgun-inside-zone.offense.json", true)]
    [InlineData("shotgun-outside-zone.offense.json", true)]
    [InlineData(Cover1File, false)]
    [InlineData(Cover2File, false)]
    [InlineData(Cover3File, false)]
    [InlineData("cover1-blitz.defense.json", false)]
    [InlineData("cover3-blitz.defense.json", false)]
    public void ValidFixture_LoadsAndPassesContractValidation(string fileName, bool offense)
    {
        PlayDefinition definition = offense
            ? PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(fileName))
            : PlaybookLoader.Load(PlaybookTestSupport.ReadBytes(fileName));

        definition.Validate();
        Assert.Equal(PlayDefinition.CurrentSchemaVersion, definition.SchemaVersion);
        Assert.False(string.IsNullOrWhiteSpace(definition.Id));
        Assert.Equal(11, definition.Slots.Count);
        Assert.Equal(11, definition.Assignments.Count);
        Assert.Equal(11, definition.Slots.Select(static slot => slot.Slot).Distinct().Count());
        Assert.Equal(11, definition.Assignments.Select(static assignment => assignment.Slot).Distinct().Count());
        Assert.All(
            definition.Assignments,
            assignment => Assert.Contains(assignment.Slot, definition.Slots.Select(static slot => slot.Slot)));
    }

    [Theory]
    [InlineData(SlantsFile)]
    [InlineData(VerticalsFile)]
    [InlineData("shotgun-levels.offense.json")]
    [InlineData("shotgun-mesh.offense.json")]
    [InlineData("shotgun-qb-draw.offense.json")]
    [InlineData("shotgun-qb-sweep.offense.json")]
    [InlineData("shotgun-inside-zone.offense.json")]
    [InlineData("shotgun-outside-zone.offense.json")]
    public void OffenseFixture_HasExpectedRoleCounts(string fileName)
    {
        PlayDefinition definition = PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(fileName));

        Assert.Single(definition.Slots, static slot => slot.Role == PositionRole.Quarterback);
        Assert.Single(definition.Slots, static slot => slot.Role == PositionRole.RunningBack);
        Assert.Equal(3, definition.Slots.Count(static slot => slot.Role == PositionRole.Receiver));
        Assert.Single(definition.Slots, static slot => slot.Role == PositionRole.TightEnd);
        Assert.Equal(
            5,
            definition.Slots.Count(
                static slot => slot.Role is PositionRole.Center or PositionRole.Guard or PositionRole.Tackle));
    }

    [Theory]
    [InlineData(Cover1File, 5, 2)]
    [InlineData(Cover2File, 0, 7)]
    [InlineData(Cover3File, 0, 7)]
    public void DefenseFixture_UsesExpectedAssignmentKinds(string fileName, int manCoverCount, int zoneCoverCount)
    {
        PlayDefinition definition = PlaybookLoader.Load(PlaybookTestSupport.ReadBytes(fileName));

        Assert.Equal(4, definition.Assignments.Count(static item => item.Kind == AssignmentKind.Rush));
        Assert.Equal(manCoverCount, definition.Assignments.Count(static item => item.Kind == AssignmentKind.ManCover));
        Assert.Equal(zoneCoverCount, definition.Assignments.Count(static item => item.Kind == AssignmentKind.ZoneCover));
        Assert.All(
            definition.Assignments.Where(static item => item.Kind == AssignmentKind.ManCover),
            static item => Assert.InRange(item.TargetSlot, 0, 21));
    }

    [Fact]
    public void SlantsFixture_UsesExpectedRouteVocabulary()
    {
        PlayDefinition definition = PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(SlantsFile));
        RouteKind[] routes = [RouteKind.Slant, RouteKind.Flat, RouteKind.Streak, RouteKind.Curl, RouteKind.Dig];

        foreach (RouteKind route in routes)
        {
            Assert.Contains(definition.Assignments, assignment => assignment.Route == route);
        }
    }

    [Fact]
    public void VerticalsFixture_UsesExpectedRouteVocabulary()
    {
        PlayDefinition definition = PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(VerticalsFile));
        RouteKind[] routes = [RouteKind.Streak, RouteKind.Post, RouteKind.Corner, RouteKind.Out];

        foreach (RouteKind route in routes)
        {
            Assert.Contains(definition.Assignments, assignment => assignment.Route == route);
        }
    }

    [Fact]
    public void LoadOffense_RejectsDefinitionWithoutQuarterback()
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(Cover1File)));

        Assert.StartsWith("Playbook: ", exception.Message);
        Assert.Contains("requires exactly one Quarterback; found 0", exception.Message);
    }

    [Fact]
    public void Load_AllowsDefensiveDefinitionWithoutQuarterback()
    {
        PlayDefinition definition = PlaybookLoader.Load(PlaybookTestSupport.ReadBytes(Cover1File));

        definition.Validate();
        Assert.DoesNotContain(definition.Slots, static slot => slot.Role == PositionRole.Quarterback);
    }

    [Fact]
    public void MoreThanOneQuarterback_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["slots"]![1]!["role"] = "Quarterback");

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("at most one Quarterback; found 2", exception.Message);
    }

    [Fact]
    public void MalformedJson_IsRejectedWithPosition()
    {
        InvalidDataException exception = PlaybookTestSupport.AssertRejected("{ \"id\": ");

        Assert.Contains("JSON is malformed at line", exception.Message);
    }

    [Fact]
    public void EmptyInput_IsRejected()
    {
        byte[] empty = [];

        var exception = Assert.Throws<InvalidDataException>(() => PlaybookLoader.Load(empty));

        Assert.StartsWith("Playbook: ", exception.Message);
        Assert.Contains("document is empty", exception.Message);
    }

    [Fact]
    public void UnknownMember_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["unexpected"] = true);

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("unknown member 'unexpected'", exception.Message);
    }

    [Fact]
    public void DuplicateJsonProperty_IsRejected()
    {
        string text = PlaybookTestSupport.ReplaceOnce(
            PlaybookTestSupport.ReadText(SlantsFile),
            "\"id\": \"shotgun-slants\",",
            "\"id\": \"shotgun-slants\",\n  \"id\": \"duplicate-id\",");

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(text);

        Assert.Contains("duplicate member 'id'", exception.Message);
    }

    [Fact]
    public void WrongSchemaVersion_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["schemaVersion"] = 2);

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("schema version 2 is not supported; expected 1", exception.Message);
    }

    [Theory]
    [InlineData("invalid/duplicate-slot.offense.json", "duplicates slot 1")]
    [InlineData("invalid/unknown-enum.offense.json", "not a valid PositionRole")]
    public void InvalidFixture_IsRejectedWithActionableMessage(string fileName, string expectedFragment)
    {
        InvalidDataException exception = PlaybookTestSupport.AssertFixtureRejected(fileName);

        Assert.Contains(expectedFragment, exception.Message);
    }

    [Fact]
    public void MissingAssignment_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["assignments"]!.AsArray().RemoveAt(0));

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("exactly one entry per slot; found 10 assignments for 11 slots", exception.Message);
    }

    [Fact]
    public void UndefinedTargetSlot_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(SlantsFile, static document =>
        {
            JsonObject assignment = PlaybookTestSupport.AssignmentForSlot(document, 2);
            assignment["targetSlot"] = 15;
        });

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("target slot 15 is not defined", exception.Message);
    }

    [Fact]
    public void NonFiniteAlignment_IsRejected()
    {
        string text = PlaybookTestSupport.ReplaceOnce(
            PlaybookTestSupport.ReadText(SlantsFile), "\"x\": -5.5", "\"x\": 1e400");

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(text);

        Assert.Contains("must be a finite number", exception.Message);
    }

    [Fact]
    public void OutOfBoundsAlignment_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["slots"]![0]!["alignmentMeters"]!["y"] = 61);

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("must be between -40 and 40", exception.Message);
    }

    [Fact]
    public void WrongMemberType_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["shotgun"] = "yes");

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("'play document.shotgun' must be a boolean", exception.Message);
    }

    [Fact]
    public void UnknownRouteName_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(SlantsFile, static document =>
        {
            JsonObject assignment = PlaybookTestSupport.AssignmentForSlot(document, 2);
            assignment["route"] = "Wheel";
        });

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("not a valid RouteKind", exception.Message);
    }

    [Fact]
    public void OversizedInMemoryDocument_IsRejected()
    {
        byte[] oversized = new byte[PlaybookLoader.MaximumDocumentBytes + 1];

        var exception = Assert.Throws<InvalidDataException>(() => PlaybookLoader.Load(oversized));

        Assert.StartsWith("Playbook: ", exception.Message);
        Assert.Contains("exceeds the 262144-byte limit", exception.Message);
    }

    [Fact]
    public void LoadFile_LoadsFixtureAndMatchesInMemoryDigest()
    {
        string path = Path.Combine(PlaybookTestSupport.PlaysDirectory, SlantsFile);

        PlayDefinition fromFile = PlaybookLoader.LoadOffenseFile(path);

        Assert.Equal(
            PlaybookTestSupport.Digest(PlaybookTestSupport.Load(SlantsFile)),
            PlaybookTestSupport.Digest(fromFile));
    }

    [Fact]
    public void LoadFile_MissingPath_IsRejected()
    {
        string missing = Path.Combine(
            Path.GetTempPath(), "opengridiron-playbook-tests", Guid.NewGuid().ToString("N") + ".json");

        var exception = Assert.Throws<FileNotFoundException>(() => PlaybookLoader.LoadFile(missing));

        Assert.StartsWith("Playbook: file was not found.", exception.Message);
    }

    [Fact]
    public void LoadFile_OversizedFile_IsRejected()
    {
        byte[] oversized = new byte[PlaybookLoader.MaximumDocumentBytes + 1];
        Array.Fill(oversized, (byte)' ');
        string path = PlaybookTestSupport.CreateTempFile(oversized);
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => PlaybookLoader.LoadFile(path));

            Assert.StartsWith("Playbook: ", exception.Message);
            Assert.Contains("exceeds the 262144-byte limit", exception.Message);
        }
        finally
        {
            PlaybookTestSupport.DeleteTempFile(path);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void LoadFile_BlankPath_IsRejected(string path)
    {
        Assert.Throws<ArgumentException>(() => PlaybookLoader.LoadFile(path));
    }

    [Fact]
    public void LegacyDocument_DefaultsToStandardConceptAndNoReadTarget()
    {
        PlayDefinition play = PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(SlantsFile));

        Assert.Equal(PlayConcept.Standard, play.Concept);
        Assert.Equal(-1, play.ReadTargetSlot);
    }

    [Theory]
    [InlineData("singleback-play-action.offense.json", PlayKind.Pass, PlayConcept.PlayAction, -1)]
    [InlineData("pistol-boot-flood.offense.json", PlayKind.Pass, PlayConcept.Bootleg, -1)]
    [InlineData("shotgun-bubble-rpo.offense.json", PlayKind.Run, PlayConcept.RunPassOption, 5)]
    public void ConceptFixture_ParsesKindConceptAndReadTarget(
        string fileName, PlayKind kind, PlayConcept concept, int readTargetSlot)
    {
        PlayDefinition play = PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(fileName));

        Assert.Equal(kind, play.Kind);
        Assert.Equal(concept, play.Concept);
        Assert.Equal(readTargetSlot, play.ReadTargetSlot);
    }

    [Theory]
    [InlineData("Tackle", true)]
    [InlineData("Receiver", false)]
    public void DesignedHandoffRejectsAnIneligibleCarrier(string role, bool eligible)
    {
        string mutated = PlaybookTestSupport.Mutate("singleback-end-around.offense.json", document =>
        {
            document["slots"]![5]!["role"] = role;
            document["slots"]![5]!["eligible"] = eligible;
        });

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);
        Assert.Contains("needs exactly one eligible back", exception.Message);
    }

    [Fact]
    public void RushLandmarkMustBeOnTheOffensiveSideOfTheLine()
    {
        string mutated = PlaybookTestSupport.Mutate("nickel-double-mug-cover0.defense.json",
            static document => document["assignments"]![4]!["zoneCenter"]!["x"] = 1f);

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);
        Assert.Contains("rush lane behind the line of scrimmage", exception.Message);
    }

    [Fact]
    public void UnknownConcept_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            SlantsFile, static document => document["concept"] = "TrickPlay");

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("not a valid PlayConcept", exception.Message);
    }

    [Fact]
    public void ConceptKindMismatch_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            "shotgun-bubble-rpo.offense.json", static document => document["concept"] = "Bootleg");

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("requires the Pass play kind", exception.Message);
    }

    [Fact]
    public void RunPassOptionWithoutReadTarget_IsRejected()
    {
        string mutated = PlaybookTestSupport.Mutate(
            "shotgun-bubble-rpo.offense.json", static document => document.Remove("readTargetSlot"));

        InvalidDataException exception = PlaybookTestSupport.AssertRejected(mutated);

        Assert.Contains("requires a receiver read target slot", exception.Message);
    }

    [Fact]
    public void ReadTargetMustReferenceADefinedEligibleSlot()
    {
        string undefined = PlaybookTestSupport.Mutate(
            "shotgun-bubble-rpo.offense.json", static document => document["readTargetSlot"] = 11);
        InvalidDataException exception = PlaybookTestSupport.AssertRejected(undefined);
        Assert.Contains("target slot 11 is not defined", exception.Message);

        string ineligible = PlaybookTestSupport.Mutate(
            "shotgun-bubble-rpo.offense.json", static document => document["readTargetSlot"] = 6);
        InvalidDataException ineligibleException = PlaybookTestSupport.AssertRejected(ineligible);
        Assert.Contains("eligible receiver with a PassRoute", ineligibleException.Message);
    }

    [Fact]
    public void LegacyDefinitionSerializationOmitsAdditiveMembers()
    {
        PlayDefinition play = PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes(SlantsFile));
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(play));

        Assert.False(document.RootElement.TryGetProperty("Concept", out _));
        Assert.False(document.RootElement.TryGetProperty("readTargetSlot", out _));
    }

    [Fact]
    public void ConceptDefinitionSerializationIncludesAdditiveMembers()
    {
        PlayDefinition play = PlaybookLoader.LoadOffense(PlaybookTestSupport.ReadBytes("shotgun-bubble-rpo.offense.json"));
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(play));

        Assert.True(document.RootElement.TryGetProperty("Concept", out JsonElement concept));
        Assert.Equal((int)PlayConcept.RunPassOption, concept.GetInt32());
        Assert.Equal(5, document.RootElement.GetProperty("readTargetSlot").GetInt32());
    }
}

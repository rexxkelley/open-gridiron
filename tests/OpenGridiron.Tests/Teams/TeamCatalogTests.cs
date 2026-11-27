// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.Teams;

/// <summary>Locates the checked-in team content and builds mutated temporary documents for negative tests.</summary>
internal static class TeamTestSupport
{
    internal static string RepositoryRoot { get; } = FindRepositoryRoot();

    internal static string TeamsDirectory => Path.Combine(RepositoryRoot, "content", "base", "teams");

    internal static TeamCatalog LoadDefault() => DefaultCatalog;

    private static TeamCatalog DefaultCatalog { get; } = TeamCatalog.LoadDefaultTeams();

    internal static string TeamFile(string id) => Path.Combine(TeamsDirectory, id + TeamCatalog.FileSuffix);

    internal static string ReadTeamText(string id) => File.ReadAllText(TeamFile(id), Encoding.UTF8);

    internal static JsonObject ParseTeam(string id) => JsonNode.Parse(ReadTeamText(id))!.AsObject();

    internal static string Mutate(string id, Action<JsonObject> mutate)
    {
        JsonObject document = ParseTeam(id);
        mutate(document);
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    internal static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Expected fixture text '{oldValue}' was not found.");
        return string.Concat(text.AsSpan(0, index), newValue, text.AsSpan(index + oldValue.Length));
    }

    internal static InvalidDataException AssertRejected(string json)
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => TeamCatalog.Load(Encoding.UTF8.GetBytes(json)));
        Assert.StartsWith("TeamCatalog: ", exception.Message);
        return exception;
    }

    internal static TempTeamDirectory CreateTempDirectory() =>
        new(Path.Combine(Path.GetTempPath(), "opengridiron-team-tests", Guid.NewGuid().ToString("N")));

    internal sealed class TempTeamDirectory : IDisposable
    {
        internal TempTeamDirectory(string path)
        {
            Path = path;
            Directory.CreateDirectory(path);
        }

        internal string Path { get; }

        internal void Write(string fileName, string content) =>
            File.WriteAllText(
                System.IO.Path.Combine(Path, fileName), content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Test cleanup is best effort; the directory is outside the repository.
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(System.IO.Path.Combine(directory.FullName, "OpenGridiron.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("The test output directory is not inside the OpenGridiron repository.");
    }
}

public sealed class TeamCatalogTests
{
    [Fact]
    public void DefaultCatalogLoadsFourValidatedTeams()
    {
        TeamCatalog catalog = TeamTestSupport.LoadDefault();
        Assert.Equal(4, catalog.Count);
        Assert.Equal(
            ["cascadia-timber", "harbor-sentinels", "ironworks-forge", "sunbelt-zephyrs"],
            catalog.Teams.Select(team => team.Id).Order(StringComparer.Ordinal).ToArray());
        foreach (TeamDefinition team in catalog.Teams)
        {
            team.Validate();
            TeamValidator.Validate(team);
            Assert.Same(team, catalog.Get(team.Id));
        }

        Assert.True(File.Exists(Path.Combine(TeamCatalog.FindDefaultDirectory(), "ironworks-forge.team.json")));
    }

    [Theory]
    [InlineData("ironworks-forge")]
    [InlineData("cascadia-timber")]
    [InlineData("sunbelt-zephyrs")]
    [InlineData("harbor-sentinels")]
    public void TeamHasACoherentFortySixPlayerDepthChart(string id)
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get(id);
        Assert.Equal(46, team.Roster.Length);
        Assert.Equal(46, team.Roster.Select(player => player.PlayerId).Distinct().Count());
        Assert.Equal(46, team.Roster.Select(player => player.JerseyNumber).Distinct().Count());
        Assert.Equal(46, team.Roster.Select(player => player.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(46, team.Roster.Select(player => (player.PrimaryRole, player.DepthOrder)).Distinct().Count());
        Assert.Equal(46, team.Roster.Select(player => player.Physical).Distinct().Count());
        Assert.Equal(46, team.Roster.Select(player => player.Contact).Distinct().Count());
        Assert.Equal(46, team.Roster.Select(player => player.Catch).Distinct().Count());
        Assert.Equal(46, team.Roster.Select(player => player.Quarterback).Distinct().Count());
        Assert.Equal(46, team.Roster.Select(player => player.Intelligence).Distinct().Count());
        foreach (IGrouping<PositionRole, RosterPlayerDefinition> group in team.Roster.GroupBy(player => player.PrimaryRole))
        {
            int[] orders = [.. group.Select(player => player.DepthOrder).Order()];
            Assert.Equal(Enumerable.Range(1, orders.Length), orders);
        }

        Assert.Equal(2, team.Roster.Count(player => player.PrimaryRole == PositionRole.Quarterback));
        Assert.Equal(3, team.Roster.Count(player => player.PrimaryRole == PositionRole.RunningBack));
        Assert.Equal(6, team.Roster.Count(player => player.PrimaryRole == PositionRole.Receiver));
        Assert.Equal(2, team.Roster.Count(player => player.PrimaryRole == PositionRole.TightEnd));
        Assert.Equal(2, team.Roster.Count(player => player.PrimaryRole == PositionRole.Center));
        Assert.Equal(4, team.Roster.Count(player => player.PrimaryRole == PositionRole.Guard));
        Assert.Equal(4, team.Roster.Count(player => player.PrimaryRole == PositionRole.Tackle));
        Assert.Equal(4, team.Roster.Count(player => player.PrimaryRole == PositionRole.End));
        Assert.Equal(4, team.Roster.Count(player => player.PrimaryRole == PositionRole.DefensiveTackle));
        Assert.Equal(6, team.Roster.Count(player => player.PrimaryRole == PositionRole.Linebacker));
        Assert.Equal(5, team.Roster.Count(player => player.PrimaryRole == PositionRole.Cornerback));
        Assert.Equal(4, team.Roster.Count(player => player.PrimaryRole == PositionRole.Safety));
        Assert.Equal(2, team.Roster.Count(player => player.Kicker is not null));
        Assert.All(team.Roster, player => Assert.InRange(player.JerseyNumber, 0, 99));
    }

    [Fact]
    public void TeamIdentitiesAndTendenciesAreDistinct()
    {
        TeamCatalog catalog = TeamTestSupport.LoadDefault();
        Assert.Equal(4, catalog.Teams.Select(team => team.Abbreviation).Distinct().Count());
        Assert.Equal(4, catalog.Teams.Select(team => team.City + " " + team.Name).Distinct().Count());
        Assert.Equal(4, catalog.Teams.Select(team => team.LogoAssetPath).Distinct().Count());

        TeamDefinition forge = catalog.Get("ironworks-forge");
        Assert.Equal("FOR", forge.Abbreviation);
        Assert.Equal("Ironworks", forge.City);
        Assert.Equal("Forge", forge.Name);
        Assert.Equal("#2f4f6f", forge.PrimaryColorHex);
        Assert.Equal("#d96b27", forge.SecondaryColorHex);
        Assert.Equal("#f0c419", forge.AccentColorHex);
        Assert.Equal(0.42f, forge.Tendencies.PassRate);
        Assert.Equal(0.44f, forge.Tendencies.BlitzRate);
        Assert.Equal(0.48f, forge.Tendencies.FourthDownAggression);

        TeamDefinition timber = catalog.Get("cascadia-timber");
        Assert.Equal("CAS", timber.Abbreviation);
        Assert.Equal("#1f5c3a", timber.PrimaryColorHex);
        Assert.Equal(0.55f, timber.Tendencies.PassRate);
        Assert.Equal(0.24f, timber.Tendencies.BlitzRate);

        TeamDefinition zephyrs = catalog.Get("sunbelt-zephyrs");
        Assert.Equal("ZEP", zephyrs.Abbreviation);
        Assert.Equal("#6d28d9", zephyrs.PrimaryColorHex);
        Assert.Equal(0.70f, zephyrs.Tendencies.PassRate);
        Assert.Equal(0.78f, zephyrs.Tendencies.Tempo);
        Assert.Equal(0.42f, zephyrs.Tendencies.DeepShotRate);

        TeamDefinition sentinels = catalog.Get("harbor-sentinels");
        Assert.Equal("SEN", sentinels.Abbreviation);
        Assert.Equal("#0f3460", sentinels.PrimaryColorHex);
        Assert.Equal(0.46f, sentinels.Tendencies.PassRate);
        Assert.Equal(0.38f, sentinels.Tendencies.Aggression);

        Assert.Equal(4, catalog.Teams.Select(team => team.Tendencies).Distinct().Count());
    }

    [Fact]
    public void AttributeProfilesReflectTeamIdentities()
    {
        TeamCatalog catalog = TeamTestSupport.LoadDefault();
        TeamDefinition forge = catalog.Get("ironworks-forge");
        TeamDefinition timber = catalog.Get("cascadia-timber");
        TeamDefinition zephyrs = catalog.Get("sunbelt-zephyrs");
        TeamDefinition sentinels = catalog.Get("harbor-sentinels");

        float forgeLine = Average(forge, PositionRole.Center, PositionRole.Guard, PositionRole.Tackle, player => player.Physical.MassKilograms);
        float timberLine = Average(timber, PositionRole.Center, PositionRole.Guard, PositionRole.Tackle, player => player.Physical.MassKilograms);
        float zephyrLine = Average(zephyrs, PositionRole.Center, PositionRole.Guard, PositionRole.Tackle, player => player.Physical.MassKilograms);
        float sentinelLine = Average(sentinels, PositionRole.Center, PositionRole.Guard, PositionRole.Tackle, player => player.Physical.MassKilograms);
        Assert.True(forgeLine > timberLine && forgeLine > zephyrLine && forgeLine > sentinelLine);

        float zephyrSpeed = Average(zephyrs, PositionRole.Receiver, player => player.Physical.MaxSprintSpeedMetersPerSecond);
        float forgeSpeed = Average(forge, PositionRole.Receiver, player => player.Physical.MaxSprintSpeedMetersPerSecond);
        float timberSpeed = Average(timber, PositionRole.Receiver, player => player.Physical.MaxSprintSpeedMetersPerSecond);
        float sentinelSpeed = Average(sentinels, PositionRole.Receiver, player => player.Physical.MaxSprintSpeedMetersPerSecond);
        Assert.True(zephyrSpeed > forgeSpeed && zephyrSpeed > timberSpeed && zephyrSpeed > sentinelSpeed);

        float timberAccuracy = Average(timber, PositionRole.Quarterback, player => player.Quarterback.Accuracy);
        float forgeAccuracy = Average(forge, PositionRole.Quarterback, player => player.Quarterback.Accuracy);
        float zephyrAccuracy = Average(zephyrs, PositionRole.Quarterback, player => player.Quarterback.Accuracy);
        float sentinelAccuracy = Average(sentinels, PositionRole.Quarterback, player => player.Quarterback.Accuracy);
        Assert.True(timberAccuracy > forgeAccuracy && timberAccuracy > zephyrAccuracy && timberAccuracy > sentinelAccuracy);

        float timberKicker = timber.Roster.Where(player => player.Kicker is not null).Max(player => player.Kicker!.Accuracy);
        float forgeKicker = forge.Roster.Where(player => player.Kicker is not null).Max(player => player.Kicker!.Accuracy);
        float zephyrKicker = zephyrs.Roster.Where(player => player.Kicker is not null).Max(player => player.Kicker!.Accuracy);
        float sentinelKicker = sentinels.Roster.Where(player => player.Kicker is not null).Max(player => player.Kicker!.Accuracy);
        Assert.True(timberKicker > forgeKicker && timberKicker > zephyrKicker && timberKicker > sentinelKicker);

        float sentinelDiscipline = Average(
            sentinels, PositionRole.Cornerback, PositionRole.Safety, player => player.Intelligence.TechniqueDiscipline);
        float timberDiscipline = Average(
            timber, PositionRole.Cornerback, PositionRole.Safety, player => player.Intelligence.TechniqueDiscipline);
        float zephyrDiscipline = Average(
            zephyrs, PositionRole.Cornerback, PositionRole.Safety, player => player.Intelligence.TechniqueDiscipline);
        float forgeDiscipline = Average(
            forge, PositionRole.Cornerback, PositionRole.Safety, player => player.Intelligence.TechniqueDiscipline);
        Assert.True(sentinelDiscipline > timberDiscipline && sentinelDiscipline > zephyrDiscipline && sentinelDiscipline > forgeDiscipline);

        float forgeRush = Average(
            forge, PositionRole.End, PositionRole.DefensiveTackle, player => player.Contact.Strength);
        float timberRush = Average(
            timber, PositionRole.End, PositionRole.DefensiveTackle, player => player.Contact.Strength);
        float zephyrRush = Average(
            zephyrs, PositionRole.End, PositionRole.DefensiveTackle, player => player.Contact.Strength);
        float sentinelRush = Average(
            sentinels, PositionRole.End, PositionRole.DefensiveTackle, player => player.Contact.Strength);
        Assert.True(forgeRush > timberRush && forgeRush > zephyrRush && forgeRush > sentinelRush);

        float zephyrBallSkills = Average(
            zephyrs, PositionRole.Cornerback, PositionRole.Safety, player => player.Catch.Hands);
        float forgeBallSkills = Average(
            forge, PositionRole.Cornerback, PositionRole.Safety, player => player.Catch.Hands);
        float timberBallSkills = Average(
            timber, PositionRole.Cornerback, PositionRole.Safety, player => player.Catch.Hands);
        float sentinelBallSkills = Average(
            sentinels, PositionRole.Cornerback, PositionRole.Safety, player => player.Catch.Hands);
        Assert.True(zephyrBallSkills > forgeBallSkills && zephyrBallSkills > timberBallSkills && zephyrBallSkills > sentinelBallSkills);
    }

    [Theory]
    [InlineData("ironworks-forge")]
    [InlineData("cascadia-timber")]
    [InlineData("sunbelt-zephyrs")]
    [InlineData("harbor-sentinels")]
    public void LogoExistsAndDeclaresCreativeCommonsAttribution(string id)
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get(id);
        string path = Path.Combine(TeamTestSupport.RepositoryRoot, team.LogoAssetPath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Missing logo asset '{team.LogoAssetPath}'.");
        string text = File.ReadAllText(path, Encoding.UTF8);
        Assert.Contains("SPDX-License-Identifier: CC-BY-4.0", text, StringComparison.Ordinal);

        XDocument document = XDocument.Parse(text);
        XElement root = Assert.IsType<XElement>(document.Root);
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("256", root.Attribute("width")?.Value);
        Assert.Equal("256", root.Attribute("height")?.Value);
        Assert.Equal("0 0 256 256", root.Attribute("viewBox")?.Value);
        Assert.NotEmpty(root.Elements());
        Assert.Single(root.Elements(), element => element.Name.LocalName == "title");
        Assert.Single(root.Elements(), element => element.Name.LocalName == "desc");
    }

    [Fact]
    public void MalformedJsonIsRejected()
    {
        InvalidDataException exception = TeamTestSupport.AssertRejected("{");
        Assert.Contains("malformed", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnknownMemberIsRejected()
    {
        string json = TeamTestSupport.Mutate(
            "ironworks-forge", static document => document["unexpected"] = true);
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("unexpected", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DuplicateJsonMemberIsRejected()
    {
        string text = TeamTestSupport.ReadTeamText("ironworks-forge");
        string json = TeamTestSupport.ReplaceOnce(
            text, "\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"schemaVersion\": 1,");
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("duplicate member", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DuplicateJerseyNumberIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            JsonArray roster = document["roster"]!.AsArray();
            roster[1]!["jerseyNumber"] = roster[0]!["jerseyNumber"]!.GetValue<int>();
        });
        TeamTestSupport.AssertRejected(json);
    }

    [Fact]
    public void DuplicatePlayerIdIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            JsonArray roster = document["roster"]!.AsArray();
            roster[1]!["playerId"] = roster[0]!["playerId"]!.GetValue<int>();
        });
        TeamTestSupport.AssertRejected(json);
    }

    [Fact]
    public void DuplicatePlayerNameIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            JsonArray roster = document["roster"]!.AsArray();
            roster[1]!["name"] = roster[0]!["name"]!.GetValue<string>();
        });
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("duplicated", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DuplicateDepthOrderIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            JsonArray roster = document["roster"]!.AsArray();
            roster[1]!["depthOrder"] = roster[0]!["depthOrder"]!.GetValue<int>();
        });
        TeamTestSupport.AssertRejected(json);
    }

    [Fact]
    public void RosterShortageIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            JsonArray roster = document["roster"]!.AsArray();
            roster.RemoveAt(roster.Count - 1);
        });
        TeamTestSupport.AssertRejected(json);
    }

    [Fact]
    public void FormationRoleShortageIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            JsonArray roster = document["roster"]!.AsArray();
            roster[1]!["primaryRole"] = "Linebacker";
            roster[1]!["depthOrder"] = 7;
        });
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("quarterbacks", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DepthOrderGapIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            document["roster"]![1]!["depthOrder"] = 5;
        });
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("contiguously", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClonedAttributePayloadIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            JsonArray roster = document["roster"]!.AsArray();
            JsonObject first = roster[0]!.AsObject();
            JsonObject second = roster[1]!.AsObject();
            second["physical"] = first["physical"]!.DeepClone();
            second["contact"] = first["contact"]!.DeepClone();
            second["catch"] = first["catch"]!.DeepClone();
            second["quarterback"] = first["quarterback"]!.DeepClone();
            second["intelligence"] = first["intelligence"]!.DeepClone();
        });
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("clones", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingSpecialistsAreRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            foreach (JsonNode? node in document["roster"]!.AsArray())
            {
                node!.AsObject().Remove("kicker");
            }
        });
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("kicker", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OutOfRangeAttributeIsRejected()
    {
        string json = TeamTestSupport.Mutate("ironworks-forge", static document =>
        {
            document["roster"]![0]!["contact"]!["strength"] = 1.5;
        });
        TeamTestSupport.AssertRejected(json);
    }

    [Fact]
    public void InvalidColorIsRejected()
    {
        string json = TeamTestSupport.Mutate(
            "ironworks-forge", static document => document["primaryColorHex"] = "navy");
        TeamTestSupport.AssertRejected(json);
    }

    [Fact]
    public void NonSvgLogoPathIsRejected()
    {
        string json = TeamTestSupport.Mutate(
            "ironworks-forge",
            static document => document["logoAssetPath"] = "content/assets/export/logos/ironworks-forge.png");
        InvalidDataException exception = TeamTestSupport.AssertRejected(json);
        Assert.Contains("svg", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OutOfRangeTendencyIsRejected()
    {
        string json = TeamTestSupport.Mutate(
            "ironworks-forge", static document => document["tendencies"]!["passRate"] = 1.2);
        TeamTestSupport.AssertRejected(json);
    }

    [Fact]
    public void DuplicateTeamIdsAcrossFilesAreRejected()
    {
        using TeamTestSupport.TempTeamDirectory temp = TeamTestSupport.CreateTempDirectory();
        string content = TeamTestSupport.ReadTeamText("ironworks-forge");
        temp.Write("first.team.json", content);
        temp.Write("second.team.json", content);
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => TeamCatalog.LoadDirectory(temp.Path));
        Assert.Contains("duplicate team id", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmptyTeamDirectoryIsRejected()
    {
        using TeamTestSupport.TempTeamDirectory temp = TeamTestSupport.CreateTempDirectory();
        temp.Write("notes.json", "{}");
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => TeamCatalog.LoadDirectory(temp.Path));
        Assert.Contains("no", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SerializedTeamsRoundTripThroughTheLoader()
    {
        foreach (TeamDefinition team in TeamTestSupport.LoadDefault().Teams)
        {
            string text = TeamCatalog.Serialize(team);
            TeamDefinition reparsed = TeamCatalog.Load(Encoding.UTF8.GetBytes(text));
            Assert.Equal(team.Id, reparsed.Id);
            Assert.Equal(team.Roster.Length, reparsed.Roster.Length);
            Assert.Equal(text, TeamCatalog.Serialize(reparsed));
        }
    }

    [Fact]
    public void UnknownTeamLookupIsRejected()
    {
        TeamCatalog catalog = TeamTestSupport.LoadDefault();
        Assert.Throws<KeyNotFoundException>(() => catalog.Get("not-a-team"));
        Assert.False(catalog.TryGet("not-a-team", out _));
    }

    private static float Average(
        TeamDefinition team, PositionRole role, Func<RosterPlayerDefinition, float> selector) =>
        Average(team, [role], selector);

    private static float Average(
        TeamDefinition team, PositionRole first, PositionRole second, Func<RosterPlayerDefinition, float> selector) =>
        Average(team, [first, second], selector);

    private static float Average(
        TeamDefinition team,
        PositionRole first,
        PositionRole second,
        PositionRole third,
        Func<RosterPlayerDefinition, float> selector) =>
        Average(team, [first, second, third], selector);

    private static float Average(
        TeamDefinition team, PositionRole[] roles, Func<RosterPlayerDefinition, float> selector) =>
        team.Roster.Where(player => roles.Contains(player.PrimaryRole)).Average(selector);
}

public sealed class RosterGeneratorTests
{
    [Theory]
    [InlineData(TeamArchetype.PowerRun, "ironworks-forge")]
    [InlineData(TeamArchetype.WestCoast, "cascadia-timber")]
    [InlineData(TeamArchetype.AirRaid, "sunbelt-zephyrs")]
    [InlineData(TeamArchetype.Lockdown, "harbor-sentinels")]
    public void CheckedInTeamMatchesCanonicalGeneratorOutput(TeamArchetype archetype, string id)
    {
        TeamDefinition generated = RosterGenerator.Generate(archetype, RosterGenerator.CanonicalSeed);
        TeamDefinition checkedIn = TeamTestSupport.LoadDefault().Get(id);
        Assert.Equal(id, generated.Id);
        Assert.Equal(TeamCatalog.Serialize(checkedIn), TeamCatalog.Serialize(generated));
    }

    [Theory]
    [InlineData(TeamArchetype.PowerRun)]
    [InlineData(TeamArchetype.WestCoast)]
    [InlineData(TeamArchetype.AirRaid)]
    [InlineData(TeamArchetype.Lockdown)]
    public void GeneratedTeamIsValidAndDeterministic(TeamArchetype archetype)
    {
        TeamDefinition first = RosterGenerator.Generate(archetype, 1234UL);
        TeamDefinition second = RosterGenerator.Generate(archetype, 1234UL);
        TeamValidator.Validate(first);
        Assert.Equal(46, first.Roster.Length);
        Assert.Equal(TeamCatalog.Serialize(first), TeamCatalog.Serialize(second));
        Assert.Equal(46, first.Roster.Select(player => player.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void DifferentSeedsAndArchetypesProduceDifferentRosters()
    {
        TeamDefinition forge2026 = RosterGenerator.Generate(TeamArchetype.PowerRun, 2026UL);
        TeamDefinition forge2027 = RosterGenerator.Generate(TeamArchetype.PowerRun, 2027UL);
        TeamDefinition airRaid2026 = RosterGenerator.Generate(TeamArchetype.AirRaid, 2026UL);
        Assert.NotEqual(TeamCatalog.Serialize(forge2026), TeamCatalog.Serialize(forge2027));
        Assert.NotEqual(TeamCatalog.Serialize(forge2026), TeamCatalog.Serialize(airRaid2026));
        Assert.NotEqual(forge2026.Id, airRaid2026.Id);
    }

    [Fact]
    public void CanonicalTeamsCarryUniqueNamesAcrossTheLeague()
    {
        string[] names =
        [
            .. TeamTestSupport.LoadDefault().Teams.SelectMany(team => team.Roster.Select(player => player.Name))
        ];
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void UnknownArchetypeIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RosterGenerator.Generate((TeamArchetype)99, RosterGenerator.CanonicalSeed));
    }
}

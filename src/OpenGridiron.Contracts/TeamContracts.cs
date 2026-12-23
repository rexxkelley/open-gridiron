// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Normalized play-calling preferences.</summary>
public sealed record CoachingTendencies(
    float PassRate = 0.55f, float Aggression = 0.5f, float BlitzRate = 0.25f,
    float Tempo = 0.5f, float FourthDownAggression = 0.35f, float DeepShotRate = 0.2f)
{
    public void Validate()
    {
        if (!(PassRate is >= 0 and <= 1 && Aggression is >= 0 and <= 1 && BlitzRate is >= 0 and <= 1 &&
            Tempo is >= 0 and <= 1 && FourthDownAggression is >= 0 and <= 1 && DeepShotRate is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(CoachingTendencies));
        }
    }
}

public sealed record RosterPlayerDefinition(
    PlayerId PlayerId, string Name, int JerseyNumber, PositionRole PrimaryRole, string Archetype,
    PlayerPhysicalProperties Physical, ContactAttributes Contact, CatchAttributes Catch,
    QuarterbackAttributes Quarterback, PlayerIntelligenceProfile Intelligence, int DepthOrder,
    KickerAttributes? Kicker = null)
{
    /// <summary>He throws with his left. Optional in team documents and left out of them when false; it changes how he is drawn, not how well he throws.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LeftHanded { get; init; }

    /// <summary>He kicks with his left. Optional, like <see cref="LeftHanded"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LeftFooted { get; init; }

    public void Validate()
    {
        if (PlayerId.Value <= 0 || !ExhibitionValidation.IsLabel(Name) || JerseyNumber is < 0 or > 99 ||
            !Enum.IsDefined(PrimaryRole) || !ExhibitionValidation.IsId(Archetype) || DepthOrder is < 1 or > 100)
        {
            throw new ArgumentException("Invalid roster player identity or depth order.");
        }

        ArgumentNullException.ThrowIfNull(Physical);
        ArgumentNullException.ThrowIfNull(Contact);
        ArgumentNullException.ThrowIfNull(Catch);
        ArgumentNullException.ThrowIfNull(Quarterback);
        ArgumentNullException.ThrowIfNull(Intelligence);
        Contact.Validate();
        Catch.Validate();
        Quarterback.Validate();
        Intelligence.Validate();
        Kicker?.Validate();
    }
}

public sealed record TeamDefinition(
    string Id, int SchemaVersion, string City, string Name, string Abbreviation,
    string PrimaryColorHex, string SecondaryColorHex, string AccentColorHex, string LogoAssetPath,
    CoachingTendencies Tendencies, ImmutableArray<RosterPlayerDefinition> Roster)
{
    public void Validate()
    {
        if (SchemaVersion != 1 || !ExhibitionValidation.IsId(Id) || !ExhibitionValidation.IsLabel(City) ||
            !ExhibitionValidation.IsLabel(Name) || Abbreviation is not { Length: >= 2 and <= 4 } ||
            !Abbreviation.All(char.IsAsciiLetterUpper) || !ValidColor(PrimaryColorHex) ||
            !ValidColor(SecondaryColorHex) || !ValidColor(AccentColorHex) ||
            !ValidAssetPath(LogoAssetPath) || Roster.IsDefault || Roster.Length is < 22 or > 100)
        {
            throw new ArgumentException("Invalid team definition.");
        }

        ArgumentNullException.ThrowIfNull(Tendencies);
        Tendencies.Validate();
        var players = new HashSet<PlayerId>();
        var numbers = new HashSet<int>();
        var depth = new HashSet<(PositionRole, int)>();
        foreach (RosterPlayerDefinition player in Roster)
        {
            ArgumentNullException.ThrowIfNull(player);
            player.Validate();
            if (!players.Add(player.PlayerId) || !numbers.Add(player.JerseyNumber) ||
                !depth.Add((player.PrimaryRole, player.DepthOrder)))
            {
                throw new ArgumentException("Team players must have unique IDs, jersey numbers and role depth orders.");
            }
        }
    }

    private static bool ValidColor(string? color) =>
        color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit);

    private static bool ValidAssetPath(string? path) =>
        path is { Length: > 0 and <= 240 } &&
        path.Split('/').All(static segment => segment is not ("." or "..") && ExhibitionValidation.IsId(segment));
}

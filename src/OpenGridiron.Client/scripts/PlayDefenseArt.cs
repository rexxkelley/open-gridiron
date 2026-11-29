// SPDX-License-Identifier: GPL-3.0-only

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>Readable zone family used to colour the pre-snap defensive diagram.</summary>
internal enum DefenseZoneFamily
{
    Deep,
    Flat,
    Hook,
    Robber
}

/// <summary>
/// One committed zone responsibility in the play frame. <c>MinXMeters</c>/<c>MaxXMeters</c> are depth from the
/// line of scrimmage; <c>MinYMeters</c>/<c>MaxYMeters</c> are lateral offsets. Rendering transforms the box through
/// <see cref="PlayRouteGeometry.Frame"/>, so both attack directions use the same committed geometry.
/// </summary>
internal readonly record struct DefenseZoneArt(
    PlayerId Defender,
    PositionRole Role,
    string Name,
    string Label,
    float MinXMeters,
    float MaxXMeters,
    float MinYMeters,
    float MaxYMeters,
    float AssignmentDepthMeters,
    float AssignmentLateralMeters,
    DefenseZoneFamily Family)
{
    internal Vector2 CenterMeters => new((MinXMeters + MaxXMeters) * 0.5f, (MinYMeters + MaxYMeters) * 0.5f);
    internal float DepthMeters => CenterMeters.X;
}

/// <summary>One committed man matchup with planar world positions.</summary>
internal readonly record struct DefenseManArt(
    PlayerId Defender, PlayerId Target, string Label, Vector2 DefenderMeters, Vector2 TargetMeters);

/// <summary>One committed pressure path with planar world positions.</summary>
internal readonly record struct DefensePressureArt(
    PlayerId Rusher, string Label, Vector2 StartMeters, Vector2 EndMeters);

/// <summary>
/// Resolved pre-snap coverage description: deep/under structure, readable key, man matchups and pressure paths.
/// Every row starts from a committed <see cref="PlayerAssignmentSnapshot"/>; zone centers come from the aligned
/// authoritative defense so a strength flip is represented exactly.
/// </summary>
internal sealed record DefenseArtDiagram(
    string Family,
    string Structure,
    string Key,
    string Banner,
    int Rushers,
    IReadOnlyList<DefenseZoneArt> Zones,
    IReadOnlyList<DefenseManArt> Man,
    IReadOnlyList<DefensePressureArt> Pressure)
{
    internal static DefenseArtDiagram Empty { get; } = new(
        "ZONE", "0 DEEP / 0 UNDER", "KEY ZONE DROP", "ZONE\nNO ASSIGNMENT", 0, [], [], []);
}

/// <summary>
/// Pure presentation projection of the defense's committed assignments. It reads the existing
/// <see cref="IntelligenceSnapshot"/> for assignment kinds, man targets and depths and the public aligned defense
/// definition for zone extents. It never writes simulation state and is only rendered when the human controls the
/// defense, so the opponent's hidden assignments stay hidden.
/// </summary>
internal static class PlayDefenseArt
{
    private const float DeepZoneDepthMeters = 12.5f;
    private const float FlatMinimumLateralMeters = 9.5f;
    private const float HookCenterHalfWidthMeters = 2.5f;
    private const float UnderBandPaddingMeters = 4f;
    private const float DeepBandNearPaddingMeters = 4f;
    private const float DeepBandFarPaddingMeters = 6f;

    internal static DefenseArtDiagram Build(PlayOptions options, DefensiveStrengthState strength,
        MatchSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(strength);
        if (snapshot?.Intelligence is not { } intelligence)
        {
            return DefenseArtDiagram.Empty;
        }

        int offenseCount = options.Offense.Slots.Count;
        PlayDefinition aligned = DefensiveStrength.AlignedDefense(
            options with { DefensiveStrengthCall = strength.Call });
        PlayAssignment[] assignments = [.. aligned.Assignments.OrderBy(static assignment => assignment.Slot)];
        PlaySlot[] slots = [.. aligned.Slots.OrderBy(static slot => slot.Slot)];
        CoverageShell shell = aligned.Shell ?? options.Shell;

        var positions = new Dictionary<PlayerId, Vector2>(snapshot.Players.Count);
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            positions[player.PlayerId] = new Vector2(player.PositionMeters.X, player.PositionMeters.Y);
        }

        var zoneEntries = new List<ZoneEntry>();
        var man = new List<DefenseManArt>();
        var pressure = new List<DefensePressureArt>();
        PlayRouteGeometry.Frame frame = PlayRouteGeometry.For(options);
        int rushers = 0;

        foreach (PlayerAssignmentSnapshot row in intelligence.Players)
        {
            int defenseIndex = row.Player.Value - offenseCount - 1;
            if (defenseIndex < 0 || defenseIndex >= assignments.Length || defenseIndex >= slots.Length ||
                !positions.TryGetValue(row.Player, out Vector2 defenderPosition))
            {
                continue;
            }

            PlayAssignment assignment = assignments[defenseIndex];
            PlaySlot slot = slots[defenseIndex];
            switch (row.Kind)
            {
                case AssignmentKind.ZoneCover:
                    zoneEntries.Add(new ZoneEntry(row.Player, slot.Role, assignment.ZoneCenter, assignment.DepthMeters));
                    break;
                case AssignmentKind.ManCover when row.TargetSlot >= 0:
                    var target = new PlayerId(row.TargetSlot + 1);
                    if (positions.TryGetValue(target, out Vector2 targetPosition))
                    {
                        PositionRole role = options.Offense.Slots.FirstOrDefault(
                            candidate => candidate.Slot == row.TargetSlot)?.Role ?? PositionRole.Receiver;
                        man.Add(new DefenseManArt(row.Player, target,
                            FormattableString.Invariant($"MAN {PlayVisuals.RoleLabel(role)}\nP{target.Value}"),
                            defenderPosition, targetPosition));
                    }

                    break;
                case AssignmentKind.Rush:
                    rushers++;
                    if (positions.TryGetValue(PlayDrill.QuarterbackId, out Vector2 quarterback))
                    {
                        Vector3 entry = frame.ToWorld(new Vector3(assignment.ZoneCenter, 0));
                        Vector2 rushTarget = assignment.ZoneCenter == Vector2.Zero
                            ? Vector2.Lerp(defenderPosition, quarterback, 0.9f)
                            : new Vector2(entry.X, entry.Y);
                        pressure.Add(new DefensePressureArt(row.Player, "RUSH", defenderPosition, rushTarget));
                    }

                    break;
                case AssignmentKind.Contain:
                    Vector3 edge = frame.Offset(new Vector3(3.5f, 0f, 0f));
                    pressure.Add(new DefensePressureArt(row.Player, "CONTAIN", defenderPosition,
                        defenderPosition + new Vector2(edge.X, edge.Y)));
                    break;
            }
        }

        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        var deep = zoneEntries.Where(static zone => zone.Depth >= DeepZoneDepthMeters)
            .OrderBy(static zone => zone.Lateral).ToList();
        var under = zoneEntries.Where(static zone => zone.Depth < DeepZoneDepthMeters)
            .OrderBy(static zone => zone.Lateral).ToList();

        float deepNear = deep.Count > 0
            ? MathF.Max(0, deep.Min(static zone => zone.Depth) - DeepBandNearPaddingMeters)
            : 0;
        float deepFar = deep.Count > 0
            ? deep.Max(static zone => zone.Depth) + DeepBandFarPaddingMeters
            : 0;
        float underFar = under.Count > 0
            ? under.Max(static zone => zone.Depth) + UnderBandPaddingMeters
            : 0;
        if (deep.Count > 0 && under.Count > 0)
        {
            underFar = MathF.Min(underFar, deepNear);
        }

        var zones = new List<DefenseZoneArt>(zoneEntries.Count);
        AddZoneBand(zones, deep, deep: true, deepNear, deepFar, sideline, shell);
        AddZoneBand(zones, under, deep: false, 0, underFar, sideline, shell);

        (string family, string structure) = DescribeCoverage(deep.Count, under.Count, man.Count, rushers);
        string key = CoverageKey(family);
        string banner = FormattableString.Invariant($"{family} · {structure}\nPRESSURE {rushers}\n{key}");
        return new DefenseArtDiagram(family, structure, key, banner, rushers, zones, man, pressure);
    }

    private static void AddZoneBand(List<DefenseZoneArt> output, List<ZoneEntry> band, bool deep, float near, float far,
        float sideline, CoverageShell shell)
    {
        // The authority publishes committed zone landmarks, not rectangle corners. Partition the band around those
        // actual landmarks so every extent follows the executed call; this geometry is presentation-only.
        for (int index = 0; index < band.Count; index++)
        {
            ZoneEntry entry = band[index];
            float minY;
            float maxY;
            if (band.Count == 1)
            {
                float halfWidth = deep ? 13f : 9f;
                minY = MathF.Max(-sideline, entry.Lateral - halfWidth);
                maxY = MathF.Min(sideline, entry.Lateral + halfWidth);
            }
            else
            {
                minY = index == 0 ? -sideline : (band[index - 1].Lateral + entry.Lateral) * 0.5f;
                maxY = index == band.Count - 1
                    ? sideline
                    : (entry.Lateral + band[index + 1].Lateral) * 0.5f;
            }

            (string name, DefenseZoneFamily family) = deep
                ? (DeepZoneName(index, band.Count, entry.Lateral), DefenseZoneFamily.Deep)
                : UnderZoneName(entry.Role, entry.Depth, entry.Lateral, shell);
            string label = FormattableString.Invariant($"{name}\n{entry.Depth:0.#}m");
            output.Add(new DefenseZoneArt(entry.Defender, entry.Role, name, label, near, far, minY, maxY,
                entry.Depth, entry.Lateral, family));
        }
    }

    private static string DeepZoneName(int index, int count, float lateral) => count switch
    {
        1 => MathF.Abs(lateral) <= 3f ? "DEEP MID" : lateral > 0 ? "DEEP L" : "DEEP R",
        2 => index == 0 ? "DEEP 1/2 R" : "DEEP 1/2 L",
        3 => index switch
        {
            0 => "DEEP 1/3 R",
            1 => "DEEP 1/3 C",
            _ => "DEEP 1/3 L"
        },
        4 => index switch
        {
            0 => "DEEP 1/4 R",
            1 => "DEEP 1/4 RC",
            2 => "DEEP 1/4 LC",
            _ => "DEEP 1/4 L"
        },
        _ => FormattableString.Invariant($"DEEP {index + 1}/{count}")
    };

    private static (string Name, DefenseZoneFamily Family) UnderZoneName(PositionRole role, float depth, float lateral,
        CoverageShell shell)
    {
        float absolute = MathF.Abs(lateral);
        if (absolute >= FlatMinimumLateralMeters)
        {
            return (lateral > 0 ? "FLAT L" : "FLAT R", DefenseZoneFamily.Flat);
        }

        if (role == PositionRole.Safety && shell == CoverageShell.Man)
        {
            return absolute <= HookCenterHalfWidthMeters
                ? ("ROBBER", DefenseZoneFamily.Robber)
                : (lateral > 0 ? "ROBBER L" : "ROBBER R", DefenseZoneFamily.Robber);
        }

        if (depth >= 8.5f)
        {
            return (lateral > 0 ? "SEAM L" : "SEAM R", DefenseZoneFamily.Hook);
        }

        return absolute <= HookCenterHalfWidthMeters
            ? ("HOOK MID", DefenseZoneFamily.Hook)
            : (lateral > 0 ? "HOOK L" : "HOOK R", DefenseZoneFamily.Hook);
    }

    private static (string Family, string Structure) DescribeCoverage(int deep, int under, int man, int rushers)
    {
        string family = deep switch
        {
            >= 4 => "QUARTERS",
            3 => "COVER 3",
            2 => "COVER 2",
            1 when man > 0 => "COVER 1",
            _ when man > 0 => "MAN",
            1 => "DEEP ZONE",
            _ => "ZONE"
        };
        string structure = family switch
        {
            "QUARTERS" => FormattableString.Invariant($"4 DEEP · {under} UNDER"),
            "COVER 3" => FormattableString.Invariant($"3 DEEP · {under} UNDER"),
            "COVER 2" => FormattableString.Invariant($"2 DEEP · {under} UNDER"),
            "COVER 1" => "1 DEEP · MAN FREE",
            "MAN" => FormattableString.Invariant($"{man} MAN"),
            "DEEP ZONE" => "1 DEEP",
            _ => FormattableString.Invariant($"{under} UNDER")
        };
        if (rushers >= 5)
        {
            structure += " · BLITZ";
        }

        return (family, structure);
    }

    private static string CoverageKey(string family) => family switch
    {
        "COVER 2" => "KEY #1 VERTICAL / #2 FLAT",
        "COVER 3" => "KEY #2 VERTICAL / CROSSERS",
        "QUARTERS" => "KEY #1 VERTICAL / #2 IN-OUT",
        "COVER 1" => "KEY TRAIL MAN / DEEP HELP",
        "MAN" => "KEY TRAIL MAN / BREAK ON BALL",
        _ => "KEY ZONE DROP / BREAK ON BALL"
    };

    private readonly record struct ZoneEntry(PlayerId Defender, PositionRole Role, Vector2 Center, float Depth)
    {
        internal float Lateral => Center.Y;
    }
}

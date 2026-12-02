// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless checks for the pre-snap defensive play art. Each diagram is built from a real PlayDrill snapshot and
/// compared with the committed assignment rows, for both attack directions and both strength calls. The final
/// section drives the production PlayView to prove ownership gating and immediate cleanup at the snap.
/// </summary>
internal static class PlayDefenseArtChecks
{
    private const int RosterSize = 22;

    public static int Run(PlayView view, PlaySetup setup)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(setup);
        PlayDefinition offense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "shotgun-verticals.offense.json"));
        string[] defenses = ["cover2", "cover3", "dime-quarters", "cover1", "cover1-blitz", "cover3-blitz"];
        int checks = 0;
        foreach (string defenseId in defenses)
        {
            PlayDefinition defense = PlaybookLoader.LoadFile(
                Path.Combine(setup.PlaysRoot, defenseId + ".defense.json"));
            CoverageShell shell = defense.Shell ?? CoverageShell.Man;
            foreach (int attackSign in new[] { 1, -1 })
            {
                foreach (DefensiveStrengthCall call in new[] { DefensiveStrengthCall.Auto, DefensiveStrengthCall.Flip })
                {
                    checks += CheckDiagram(offense, defense, shell, attackSign, call, defenseId);
                }
            }
        }

        CheckOwnershipAndSnapCleanup(view, offense, setup);
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_PLAY_DEFENSE_ART_OK examples={checks} directions=2 strengths=2 families=6"));
        return checks;
    }

    private static int CheckDiagram(PlayDefinition offense, PlayDefinition defense, CoverageShell shell,
        int attackSign, DefensiveStrengthCall call, string defenseId)
    {
        float lineOfScrimmage = (25f - 50f) * (float)FootballUnits.MetersPerYard * attackSign;
        var options = new PlayOptions(offense, defense, shell, 42, ScriptedQuarterback: true, AbilityOverrides: null,
            IncludeDecisionDiagnostics: false, LineOfScrimmageXMeters: lineOfScrimmage, AttackSign: attackSign,
            FullField: true)
        {
            DefensiveStrengthCall = call
        };
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot snapshot = runner.Snapshot;
        IntelligenceSnapshot intelligence = snapshot.Intelligence ??
            throw new InvalidOperationException("The defensive play art requires the committed intelligence projection.");
        DefensiveStrengthState strength = DefensiveStrength.Resolve(options);
        DefenseArtDiagram art = PlayDefenseArt.Build(options, strength, snapshot);

        int offenseCount = offense.Slots.Count;
        var defenseRows = intelligence.Players.Where(row => row.Player.Value > offenseCount).ToArray();
        Require(defenseRows.Length == 11, "The defensive art fixture must publish eleven committed defenders.");
        Require(art.Zones.Count == defenseRows.Count(row => row.Kind == AssignmentKind.ZoneCover),
            $"{defenseId} {call} {attackSign}: every committed zone assignment needs one zone extent.");
        Require(art.Man.Count == defenseRows.Count(row => row.Kind == AssignmentKind.ManCover),
            $"{defenseId} {call} {attackSign}: every committed man assignment needs one matchup.");
        Require(art.Pressure.Count(path => path.Label == "RUSH") ==
                defenseRows.Count(row => row.Kind == AssignmentKind.Rush),
            $"{defenseId} {call} {attackSign}: every committed rush needs one pressure path.");

        foreach (DefenseZoneArt zone in art.Zones)
        {
            PlayerAssignmentSnapshot row = defenseRows.Single(candidate => candidate.Player == zone.Defender);
            Require(row.Kind == AssignmentKind.ZoneCover,
                $"{defenseId}: zone art must come from a committed ZoneCover row.");
            Require(MathF.Abs(row.DepthMeters - zone.AssignmentDepthMeters) < 0.01f,
                $"{defenseId}: zone depth must match the committed assignment depth.");
            Require(zone.MaxXMeters > zone.MinXMeters && zone.MaxYMeters > zone.MinYMeters,
                $"{defenseId}: every zone needs a positive extent.");
            Require(zone.Label.Contains('\n', StringComparison.Ordinal) &&
                    zone.Label.Contains('m', StringComparison.Ordinal),
                $"{defenseId}: zone labels publish a readable name and depth.");

            int defenseIndex = zone.Defender.Value - offenseCount - 1;
            PlayAssignment authored = defense.Assignments.OrderBy(static assignment => assignment.Slot)
                .ElementAt(defenseIndex);
            float expectedLateral = strength.Mirrored ? -authored.ZoneCenter.Y : authored.ZoneCenter.Y;
            Require(MathF.Abs(zone.AssignmentLateralMeters - expectedLateral) < 0.01f,
                $"{defenseId} {call}: zone landmarks must follow the authoritative strength alignment.");

            NumericsVector3 world = PlayRouteGeometry.For(options)
                .ToWorld(new NumericsVector3(zone.CenterMeters.X, zone.CenterMeters.Y, 0));
            Require((world.X - lineOfScrimmage) * attackSign > 0,
                $"{defenseId} {attackSign}: zone centers must sit downfield of the line.");
            Require(MathF.Abs(world.Y - attackSign * zone.CenterMeters.Y) < 0.01f,
                $"{defenseId} {attackSign}: zone lateral geometry must mirror with the attack direction.");
        }

        foreach (DefenseManArt matchup in art.Man)
        {
            PlayerAssignmentSnapshot row = defenseRows.Single(candidate => candidate.Player == matchup.Defender);
            Require(row.Kind == AssignmentKind.ManCover && row.TargetSlot == matchup.Target.Value - 1,
                $"{defenseId}: man art must point at the committed target slot.");
        }

        foreach (DefensePressureArt path in art.Pressure.Where(candidate => candidate.Label == "RUSH"))
        {
            PlayerAssignmentSnapshot row = defenseRows.Single(candidate => candidate.Player == path.Rusher);
            Require(row.Kind == AssignmentKind.Rush,
                $"{defenseId}: pressure art must come from a committed Rush row.");
        }

        string expectedFamily = defenseId switch
        {
            "cover2" => "COVER 2",
            "cover3" or "cover3-blitz" => "COVER 3",
            "dime-quarters" => "QUARTERS",
            "cover1" or "cover1-blitz" => "COVER 1",
            _ => "ZONE"
        };
        Require(art.Family == expectedFamily,
            $"{defenseId}: expected {expectedFamily}, published {art.Family}.");
        Require(art.Banner.Contains(expectedFamily, StringComparison.Ordinal) &&
                art.Banner.Contains(art.Key, StringComparison.Ordinal),
            $"{defenseId}: the banner must publish the coverage family and key.");
        if (defenseId is "cover1-blitz" or "cover3-blitz")
        {
            Require(art.Structure.Contains("BLITZ", StringComparison.Ordinal) && art.Rushers >= 5,
                $"{defenseId}: a five-man pressure call must report BLITZ.");
        }

        CheckZoneNames(defenseId, art);
        return 1;
    }

    private static void CheckZoneNames(string defenseId, DefenseArtDiagram art)
    {
        string[] zoneNames = [.. art.Zones.Select(static zone => zone.Name)];
        switch (defenseId)
        {
            case "cover2":
                Require(zoneNames.Contains("DEEP 1/2 L") && zoneNames.Contains("DEEP 1/2 R"),
                    "Cover 2 must label both deep halves.");
                Require(zoneNames.Contains("FLAT L") && zoneNames.Contains("FLAT R") &&
                        zoneNames.Contains("HOOK MID"), "Cover 2 must label the flats and middle hook.");
                Require(art.Key.Contains("#1 VERTICAL", StringComparison.Ordinal) &&
                        art.Key.Contains("#2 FLAT", StringComparison.Ordinal),
                    "Cover 2 must publish the deep-half/flat key.");
                break;
            case "cover3":
                Require(zoneNames.Contains("DEEP 1/3 L") && zoneNames.Contains("DEEP 1/3 C") &&
                        zoneNames.Contains("DEEP 1/3 R"), "Cover 3 must label all three deep thirds.");
                Require(art.Key.Contains("#2 VERTICAL", StringComparison.Ordinal),
                    "Cover 3 must publish the #2 vertical key.");
                break;
            case "dime-quarters":
                Require(zoneNames.Contains("DEEP 1/4 LC") && zoneNames.Contains("DEEP 1/4 RC"),
                    "Quarters must label four deep quarter zones.");
                Require(art.Key.Contains("#2 IN-OUT", StringComparison.Ordinal),
                    "Quarters must publish the in/out key.");
                break;
            case "cover1":
            case "cover1-blitz":
                Require(art.Man.Count == 5,
                    $"{defenseId}: Cover 1 must publish five man matchups.");
                Require(art.Key.Contains("TRAIL MAN", StringComparison.Ordinal),
                    $"{defenseId}: Cover 1 must publish the trail-man key.");
                break;
        }
    }

    private static void CheckOwnershipAndSnapCleanup(PlayView view, PlayDefinition offense, PlaySetup setup)
    {
        PlayDefinition cover2 = PlaybookLoader.LoadFile(Path.Combine(setup.PlaysRoot, "cover2.defense.json"));
        var options = new PlayOptions(offense, cover2, CoverageShell.Cover2, 42);
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot snapshot = runner.Snapshot;
        var motions = new Dictionary<PlayerId, PracticeMotion>();
        var frame = new PlayFrameState(PlayPhase.PreSnap, options, null, string.Empty, null, null);

        view.SetOptions(options);
        view.Reset(snapshot);
        view.SetManualControl(PlayDrill.QuarterbackId, controllingDefense: false);
        view.SetFrame(frame);
        view.SetPlayArtInspect(false);
        view.Present(snapshot, snapshot, 1, motions, paused: false, CommandRejection.None, "offense owns art");
        Require(view.OffenseRoutePreviewVisible && !view.DefenseArtVisible,
            "A human on offense may see only their own route art, never the opponent's defensive assignments.");

        view.SetManualControl(new PlayerId(offense.Slots.Count + 1), controllingDefense: true);
        view.Present(snapshot, snapshot, 1, motions, paused: false, CommandRejection.None, "defense owns art");
        Require(view.DefenseArtVisible && !view.OffenseRoutePreviewVisible,
            "A human on defense must see defensive play art and no opponent routes.");
        Require(view.DefenseArtZoneCount > 0 && view.DefenseArtManCount == 0 &&
                view.DefenseArtPressureCount > 0,
            "The Cover 2 diagram must publish zones and pressure without inventing man matchups.");
        Require(view.DefenseArtBannerText.Contains("COVER 2", StringComparison.Ordinal) &&
                !view.DefenseArtBannerText.Contains('\n') && view.DefenseArtLabelCount == 0,
            "GF-10: the default defense art names the coverage only and draws no zone, man or pressure text.");
        view.SetPlayArtInspect(true);
        view.Present(snapshot, snapshot, 1, motions, paused: false, CommandRejection.None, "defense inspect");
        Require(view.DefenseArtLabelCount > 0 && view.DefenseArtBannerText.Contains("PRESSURE", StringComparison.Ordinal),
            "Inspect mode must restore the zone labels and the full coverage key.");
        view.SetPlayArtInspect(false);
        view.Present(snapshot, snapshot, 1, motions, paused: false, CommandRejection.None, "defense default");
        Require(view.DefenseArtLabelCount == 0, "Leaving inspect mode must hide the defense labels.");

        var flipOptions = options with { DefensiveStrengthCall = DefensiveStrengthCall.Flip };
        using MatchRunner flipped = PlayDrill.Create(flipOptions);
        MatchSnapshot flippedSnapshot = flipped.Snapshot;
        view.SetOptions(flipOptions);
        view.Reset(flippedSnapshot);
        view.SetManualControl(new PlayerId(offense.Slots.Count + 1), controllingDefense: true);
        view.SetDefensiveStrength(DefensiveStrength.Resolve(flipOptions));
        view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, flipOptions, null, string.Empty, null, null));
        view.Present(flippedSnapshot, flippedSnapshot, 1, motions, paused: false, CommandRejection.None,
            "flipped art");
        Require(view.DefenseArtVisible,
            "A strength flip must keep the defense's play art visible and refreshed.");
        IReadOnlyList<DefenseZoneArt> flippedZones = view.DefenseArtZones;
        Require(flippedZones.Count > 0 && flippedZones.Any(static zone => MathF.Abs(zone.CenterMeters.Y) > 0.5f),
            "A flipped call must publish the updated zone geometry.");

        view.SetFrame(new PlayFrameState(PlayPhase.Live, flipOptions, null, string.Empty, null, null));
        view.Present(flippedSnapshot, flippedSnapshot, 1, motions, paused: false, CommandRejection.None,
            "snapped art");
        Require(!view.DefenseArtVisible && !view.OffenseRoutePreviewVisible,
            "Both play-art previews must clean up immediately when the snap starts the live phase.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

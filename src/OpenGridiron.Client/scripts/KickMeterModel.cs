// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;

namespace OpenGridiron.Client;

/// <summary>
/// Read-only text and geometry for the kick meter. It consumes the committed snapshot, ruleset and
/// the resolver's noise-free <see cref="KickPreviewSnapshot"/>; it never decides make, miss, spot or
/// possession. Weather is the only environment value the match config publishes, and this base has
/// no authoritative wind vector, so the cue reports calm honestly instead of inventing a direction.
/// </summary>
internal static class KickMeterModel
{
    private const float Yard = (float)FootballUnits.MetersPerYard;
    private const float Foot = (float)FootballUnits.MetersPerFoot;
    // Mirrors OnsideContest.LegalTravelMeters, which is ten yards, for the squib cue only.
    private const float RestrainingLineYards = 10f;
    // Matches FootballProperties.Reference.RadiusMeters; used only by the advisory "ON LINE" label.
    private const float BallRadiusMeters = 0.11f;

    internal static KickMeterReadout Describe(
        ExhibitionSnapshot snapshot, KickKind kind, KickIntent intent, KickPreviewSnapshot? preview)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        DownDistanceState down = snapshot.DownDistance;
        RulesetDefinition rules = snapshot.Config.Ruleset;
        float lineOfScrimmage = down.LineOfScrimmageYardsFromOwnGoal;
        int direction = kind is KickKind.Kickoff or KickKind.OnsideKick ? -down.AttackSign : down.AttackSign;
        float attemptYards = 117f - lineOfScrimmage;
        float expectedCarryYards = preview is { } p ? p.CarryMeters / Yard : 0;
        float hangSeconds = preview is { } h ? h.HangTimeSeconds : 0;

        (string profile, string style, string attempt) = kind switch
        {
            KickKind.Kickoff => ("KICKOFF", "DEEP",
                string.Create(CultureInfo.InvariantCulture,
                    $"TEE OWN {rules.KickoffSpotYards:0} · LANDING ZONE OPP {rules.KickoffLandingZoneStartYards:0}-{rules.KickoffLandingZoneEndYards:0}")),
            KickKind.OnsideKick => ("ONSIDE KICK", "SQUIB",
                "SQUIB · CROSS THE 10 YD RESTRAINING LINE"),
            KickKind.Punt => ("PUNT", "PLACEMENT",
                string.Create(CultureInfo.InvariantCulture,
                    $"FROM OWN {lineOfScrimmage:0} · {100f - lineOfScrimmage:0} YD TO GOAL")),
            KickKind.ExtraPoint => ("EXTRA POINT", "PLACEMENT",
                string.Create(CultureInfo.InvariantCulture, $"{attemptYards:0} YD ATTEMPT")),
            _ => ("FIELD GOAL", "PLACEMENT",
                string.Create(CultureInfo.InvariantCulture, $"{attemptYards:0} YD ATTEMPT"))
        };

        string aim = FormatAim(intent.AimOffsetRadians);
        string aimDetail = kind switch
        {
            KickKind.FieldGoal or KickKind.ExtraPoint => FormatGoalAim(preview, direction, rules),
            KickKind.OnsideKick => FormatOnsideAim(preview),
            _ => FormatLandingAim(preview, direction)
        };
        bool aimOnTarget = kind switch
        {
            KickKind.FieldGoal or KickKind.ExtraPoint => preview?.EndLineCrossingYMeters is { } y &&
                MathF.Abs(y) + BallRadiusMeters < rules.WidthMeters * 0.5f,
            KickKind.OnsideKick => preview is { } onside && onside.CarryMeters / Yard >= RestrainingLineYards,
            _ => preview is { } landing && MathF.Abs(landing.LandingSpotMeters.Y) <
                (float)FieldDimensions.Reference.SidelineYMeters
        };

        (string distance, string verdict, bool reaches) = kind switch
        {
            KickKind.FieldGoal or KickKind.ExtraPoint => GoalDistance(preview, expectedCarryYards, attemptYards,
                hangSeconds),
            KickKind.OnsideKick => OnsideDistance(expectedCarryYards, hangSeconds),
            KickKind.Kickoff => LandingDistance(preview, direction, rules, hangSeconds, kickoff: true),
            _ => LandingDistance(preview, direction, rules, hangSeconds, kickoff: false)
        };

        return new KickMeterReadout(profile, style, attempt, distance, verdict, reaches, aim, aimDetail,
            aimOnTarget, "WIND: CALM",
            $"WEATHER PROFILE: {FormatWeather(snapshot.Config.WeatherProfile)}", false,
            expectedCarryYards, attemptYards);
    }

    private static (string Distance, string Verdict, bool Reaches) GoalDistance(
        KickPreviewSnapshot? preview, float carryYards, float attemptYards, float hangSeconds)
    {
        if (preview is null)
        {
            return ("EXPECTED CARRY -- YD · NO PREVIEW", "NO PREVIEW", false);
        }

        bool reaches = preview.Value.EndLineCrossingYMeters is not null;
        string distance = string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED CARRY {carryYards:0} YD · HANG {hangSeconds:0.0} S · NEED {attemptYards:0} YD");
        string verdict = reaches
            ? "POWER REACHES THE POSTS"
            : string.Create(CultureInfo.InvariantCulture, $"SHORT BY {attemptYards - carryYards:0} YD");
        return (distance, verdict, reaches);
    }

    private static (string Distance, string Verdict, bool Reaches) OnsideDistance(float carryYards, float hangSeconds)
    {
        bool legal = carryYards >= RestrainingLineYards;
        string distance = string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED TRAVEL {carryYards:0} YD · HANG {hangSeconds:0.0} S · LEGAL CROSS 10 YD");
        return (distance, legal ? "PAST THE RESTRAINING LINE" : "SHORT OF THE RESTRAINING LINE", legal);
    }

    private static (string Distance, string Verdict, bool Reaches) LandingDistance(
        KickPreviewSnapshot? preview, int direction, RulesetDefinition rules, float hangSeconds, bool kickoff)
    {
        if (preview is not { } value)
        {
            return ("EXPECTED CARRY -- YD · NO PREVIEW", "NO PREVIEW", false);
        }

        float carryYards = value.CarryMeters / Yard;
        string landing = FieldPosition(value.LandingSpotMeters.X, direction);
        string distance = string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED CARRY {carryYards:0} YD · HANG {hangSeconds:0.0} S · LAND {landing}");
        if (MathF.Abs(value.LandingSpotMeters.Y) >= (float)FieldDimensions.Reference.SidelineYMeters)
        {
            return (distance, "OUT OF BOUNDS", false);
        }

        if (!kickoff)
        {
            return (distance, "LANDING IN BOUNDS", true);
        }

        KickoffLandingZoneBounds zone = KickoffCueMath.ComputeLandingZone(rules, direction,
            FieldDimensions.Reference.WidthMeters);
        string verdict = KickoffCueMath.ClassifyPoint(value.LandingSpotMeters, zone) switch
        {
            KickoffZoneStatus.InLandingZone => "IN THE LANDING ZONE",
            KickoffZoneStatus.EndZone => "END ZONE · TOUCHBACK",
            KickoffZoneStatus.ShortOfZone => "SHORT OF THE LANDING ZONE",
            _ => "OUT OF BOUNDS"
        };
        return (distance, verdict, verdict is "IN THE LANDING ZONE" or "END ZONE · TOUCHBACK");
    }

    private static string FormatAim(float aimRadians)
    {
        float degrees = MathF.Abs(Mathf.RadToDeg(aimRadians));
        if (degrees < 0.05f)
        {
            return "AIM CENTER";
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"AIM {degrees:0.0}° {(aimRadians > 0 ? "LEFT" : "RIGHT")}");
    }

    private static string FormatGoalAim(KickPreviewSnapshot? preview, int direction, RulesetDefinition rules)
    {
        if (preview?.EndLineCrossingYMeters is not { } crossingY)
        {
            return "WILL NOT REACH THE UPRIGHTS";
        }

        float leftMeters = direction * crossingY;
        float height = preview!.Value.EndLineCrossingZMeters ?? 0;
        float halfWidth = rules.WidthMeters * 0.5f;
        bool onLine = MathF.Abs(crossingY) + BallRadiusMeters < halfWidth;
        // Display in football units (ADR-019): feet off the center of the uprights and feet over the bar.
        float leftFeet = leftMeters / Foot;
        string side = MathF.Abs(leftFeet) < 0.5f
            ? "CENTER"
            : string.Create(CultureInfo.InvariantCulture,
                $"{MathF.Abs(leftFeet):0} FT {(leftFeet > 0 ? "LEFT" : "RIGHT")}");
        string verdict = onLine ? "ON LINE" : "OFF TARGET";
        string crossing = side == "CENTER" ? "SPLITS THE UPRIGHTS" : $"CROSSES {side} OF CENTER";
        float clearance = (height - rules.CrossbarHeightMeters) / Foot;
        string bar = clearance >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"CLEARS BAR BY {clearance:0} FT")
            : string.Create(CultureInfo.InvariantCulture, $"UNDER BAR BY {-clearance:0} FT");
        return FormattableString.Invariant($"{crossing} · POSTS ±{halfWidth / Foot:0.0} FT · {bar} · {verdict}");
    }

    private static string FormatLandingAim(KickPreviewSnapshot? preview, int direction)
    {
        if (preview is not { } value)
        {
            return "NO LANDING PREVIEW";
        }

        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        float fromSideline = sideline - MathF.Abs(value.LandingSpotMeters.Y);
        string lane = string.Create(CultureInfo.InvariantCulture,
            $"LAND {FieldPosition(value.LandingSpotMeters.X, direction)} · " +
            $"{MathF.Max(0, fromSideline) / Yard:0} YD FROM SIDELINE");
        return fromSideline <= 0
            ? lane + " · OUT OF BOUNDS"
            : lane;
    }

    private static string FormatOnsideAim(KickPreviewSnapshot? preview) =>
        preview is { } value
            ? string.Create(CultureInfo.InvariantCulture,
                $"TRAVEL {value.CarryMeters / Yard:0} YD ALONG THE AIM LINE · " +
                $"{MathF.Abs(value.LandingSpotMeters.Y) / Yard:0} YD OFF CENTER")
            : "AIM LINE UNAVAILABLE";

    internal static string FieldPosition(float worldX, int direction)
    {
        float goalLine = (float)FieldDimensions.Reference.GoalLineXMeters;
        float ownYards = (direction * worldX + goalLine) / Yard;
        if (ownYards < 0)
        {
            return "BEHIND OWN GOAL";
        }

        if (ownYards > 100)
        {
            return "END ZONE";
        }

        return ownYards <= 50
            ? string.Create(CultureInfo.InvariantCulture, $"OWN {ownYards:0}")
            : string.Create(CultureInfo.InvariantCulture, $"OPP {100 - ownYards:0}");
    }

    private static string FormatWeather(string profile) =>
        string.IsNullOrWhiteSpace(profile) ? "CLEAR" : profile.ToUpperInvariant().Replace('_', ' ');
}

/// <summary>Presentation-only kick meter text. No member is an authoritative ruling.</summary>
internal readonly record struct KickMeterReadout(
    string Profile,
    string Style,
    string Attempt,
    string Distance,
    string Verdict,
    bool PowerReaches,
    string Aim,
    string AimDetail,
    bool AimOnTarget,
    string Wind,
    string Weather,
    bool HasAuthoritativeWind,
    float ExpectedCarryYards,
    float RequiredYards);

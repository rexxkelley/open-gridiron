// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using OpenGridiron.Contracts;
using NumericsVector2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

internal sealed record PassingSetup(PassingOptions Options, PassStyle Style, PassingDebug Debug);

/// <summary>Parses the M2 presentation options without creating a second authority.</summary>
internal static class PassingOptionsParser
{
    public const float MaximumPlacementMeters = 4;
    public const float PlacementStepMeters = 0.5f;
    private static readonly RouteKind[] Routes = Enum.GetValues<RouteKind>();

    public static PassingSetup Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < args.Count; index++)
        {
            string option = args[index];
            if (!option.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Unexpected passing argument '{option}'.");
            }

            if (option is "--passing" or "--passing-check" or "--require-rig" or "--require-m2-assets")
            {
                continue;
            }

            if (!IsValueOption(option))
            {
                throw new ArgumentException($"Unknown passing option '{option}'.");
            }

            if (values.ContainsKey(option))
            {
                throw new ArgumentException($"Passing option '{option}' may be specified only once.");
            }

            if (index + 1 == args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Passing option '{option}' requires one value.");
            }

            values.Add(option, args[index + 1]);
            index++;
        }

        ulong seed = values.TryGetValue("--seed", out string? seedText) ? ParseSeed(seedText) : 42;
        int players = values.TryGetValue("--players", out string? playerText) ? ParsePlayers(playerText) : 5;
        SnapStyle snap = values.TryGetValue("--snap", out string? snapText) ? ParseSnap(snapText) : SnapStyle.Shotgun;
        RouteKind route = values.TryGetValue("--route", out string? routeText) ? ParseRoute(routeText) : RouteKind.Slant;
        PassStyle style = values.TryGetValue("--style", out string? styleText) ? ParseStyle(styleText) : PassStyle.Touch;
        PassingDebug debug = values.TryGetValue("--debug", out string? debugText) ? ParseDebug(debugText) : PassingDebug.All;
        var options = new PassingOptions(Snap: snap, PrimaryRoute: route, Seed: seed, PlayerCount: players);
        return new PassingSetup(options, style, debug);
    }

    public static bool IsValueOption(string option) => option is "--seed" or "--players" or "--snap" or "--route" or "--style" or "--debug";

    public static NumericsVector2 ClampPlacement(NumericsVector2 placement)
    {
        if (!float.IsFinite(placement.X) || !float.IsFinite(placement.Y))
        {
            return default;
        }

        return placement.LengthSquared() > MaximumPlacementMeters * MaximumPlacementMeters
            ? NumericsVector2.Normalize(placement) * MaximumPlacementMeters
            : placement;
    }

    public static string Name(SnapStyle style) => style switch
    {
        SnapStyle.Shotgun => "Shotgun",
        SnapStyle.UnderCenter => "Under center",
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };

    public static string Name(PassStyle style) => style switch
    {
        PassStyle.Touch => "Touch",
        PassStyle.Bullet => "Bullet",
        PassStyle.Lob => "Lob",
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };

    public static string Name(RouteKind route) => route.ToString();

    public static string Name(PassingDebug debug) => debug.ToString();

    public static RouteKind NextRoute(RouteKind route)
    {
        int index = Array.IndexOf(Routes, route);
        return index < 0 ? Routes[0] : Routes[(index + 1) % Routes.Length];
    }

    public static PassStyle NextStyle(PassStyle style) => style switch
    {
        PassStyle.Touch => PassStyle.Bullet,
        PassStyle.Bullet => PassStyle.Lob,
        PassStyle.Lob => PassStyle.Touch,
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };

    public static SnapStyle Toggle(SnapStyle style) => style switch
    {
        SnapStyle.Shotgun => SnapStyle.UnderCenter,
        SnapStyle.UnderCenter => SnapStyle.Shotgun,
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };

    private static ulong ParseSeed(string text) => ulong.TryParse(text, NumberStyles.Integer,
        CultureInfo.InvariantCulture, out ulong seed)
        ? seed
        : throw new ArgumentException("--seed requires an unsigned 64-bit integer.");

    private static int ParsePlayers(string text)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int players) ||
            players is < 3 or > 22)
        {
            throw new ArgumentException("--players must be an integer from 3 through 22.");
        }

        return players;
    }

    private static SnapStyle ParseSnap(string text) => text.Replace("-", "", StringComparison.Ordinal)
        .Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant() switch
    {
        "SHOTGUN" => SnapStyle.Shotgun,
        "UNDERCENTER" => SnapStyle.UnderCenter,
        _ => throw new ArgumentException("--snap must be shotgun or under-center.")
    };

    private static RouteKind ParseRoute(string text) => Enum.TryParse(text, ignoreCase: true, out RouteKind route) &&
        Enum.IsDefined(route)
        ? route
        : throw new ArgumentException(
            "--route must be one of Slant, Streak, Curl, Out, Dig, Post, Corner, Flat or Drag.");

    private static PassStyle ParseStyle(string text) => Enum.TryParse(text, ignoreCase: true, out PassStyle style) &&
        Enum.IsDefined(style)
        ? style
        : throw new ArgumentException("--style must be touch, bullet or lob.");

    private static PassingDebug ParseDebug(string text) => Enum.TryParse(text, ignoreCase: true, out PassingDebug debug) &&
        Enum.IsDefined(debug)
        ? debug
        : throw new ArgumentException("--debug must be off, route, ball, reach or all.");
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Optional client debug pages for the M3 contact drills.</summary>
internal enum ContactDebug
{
    Off,
    Contact,
    Log,
    All
}

internal sealed record ContactSetup(ContactOptions Options, ContactDebug Debug);

/// <summary>Parses the M3 presentation options without creating a second authority.</summary>
internal static class ContactOptionsParser
{
    private const int MaximumDefenders = 21;
    private const int MaximumBlockers = 3;

    public static ContactSetup Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < args.Count; index++)
        {
            string option = args[index];
            if (!option.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Unexpected contact argument '{option}'.");
            }

            if (option is "--contact" or "--contact-check")
            {
                continue;
            }

            if (!IsValueOption(option))
            {
                throw new ArgumentException($"Unknown contact option '{option}'.");
            }

            if (values.ContainsKey(option))
            {
                throw new ArgumentException($"Contact option '{option}' may be specified only once.");
            }

            if (index + 1 == args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Contact option '{option}' requires one value.");
            }

            values.Add(option, args[index + 1]);
            index++;
        }

        ContactDrillKind drill = values.TryGetValue("--drill", out string? drillText)
            ? ParseDrill(drillText)
            : ContactDrillKind.OpenFieldTackle;
        ulong seed = values.TryGetValue("--seed", out string? seedText) ? ParseSeed(seedText) : 42;
        int defenders = values.TryGetValue("--defenders", out string? defenderText)
            ? ParseDefenders(defenderText)
            : 1;
        bool blockersSpecified = values.TryGetValue("--blockers", out string? blockerText);
        int blockers = blockersSpecified ? ParseBlockers(blockerText!) : drill == ContactDrillKind.LineBattle ? 1 : 0;
        float angle = values.TryGetValue("--angle", out string? angleText) ? ParseAngle(angleText) : 0;
        float speed = values.TryGetValue("--carrier-speed", out string? speedText) ? ParseCarrierSpeed(speedText) : 1;
        ContactDebug debug = values.TryGetValue("--debug", out string? debugText) ? ParseDebug(debugText) : ContactDebug.Off;

        if (drill == ContactDrillKind.LineBattle && blockers < 1)
        {
            throw new ArgumentException("--drill line-battle requires at least one blocker; omit --blockers for the default.");
        }

        if (drill == ContactDrillKind.CarrierContact && defenders + blockers > MaximumDefenders)
        {
            throw new ArgumentException("--drill carrier-contact accepts at most 21 defenders and blockers together.");
        }

        var options = new ContactOptions(drill, seed, defenders, blockers, null, null, null, angle, speed);
        options.Validate();
        return new ContactSetup(options, debug);
    }

    public static bool IsValueOption(string option) => option is
        "--drill" or "--seed" or "--defenders" or "--blockers" or "--angle" or "--carrier-speed" or "--debug";

    public static string Name(ContactDrillKind drill) => drill switch
    {
        ContactDrillKind.OpenFieldTackle => "Open-field tackle",
        ContactDrillKind.LineBattle => "Line battle",
        ContactDrillKind.ContestedPassing => "Contested passing",
        ContactDrillKind.CarrierContact => "Carrier contact",
        _ => throw new ArgumentOutOfRangeException(nameof(drill))
    };

    public static string Name(ContactDebug debug) => debug switch
    {
        ContactDebug.Off => "Off",
        ContactDebug.Contact => "Contact",
        ContactDebug.Log => "Log",
        ContactDebug.All => "All",
        _ => throw new ArgumentOutOfRangeException(nameof(debug))
    };

    public static ContactDebug NextDebug(ContactDebug debug) => debug switch
    {
        ContactDebug.Off => ContactDebug.Contact,
        ContactDebug.Contact => ContactDebug.Log,
        ContactDebug.Log => ContactDebug.All,
        ContactDebug.All => ContactDebug.Off,
        _ => throw new ArgumentOutOfRangeException(nameof(debug))
    };

    private static ContactDrillKind ParseDrill(string text) =>
        text.Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal)
            .ToUpperInvariant() switch
        {
            "OPENFIELD" or "OPENFIELDTACKLE" => ContactDrillKind.OpenFieldTackle,
            "LINEBATTLE" => ContactDrillKind.LineBattle,
            "CONTESTED" or "CONTESTEDPASSING" => ContactDrillKind.ContestedPassing,
            "CARRIERCONTACT" => ContactDrillKind.CarrierContact,
            _ => throw new ArgumentException(
                "--drill must be open-field, line-battle, contested or carrier-contact.")
        };

    private static ulong ParseSeed(string text) => ulong.TryParse(text, NumberStyles.Integer,
        CultureInfo.InvariantCulture, out ulong seed)
        ? seed
        : throw new ArgumentException("--seed requires an unsigned 64-bit integer.");

    private static int ParseDefenders(string text)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int defenders) ||
            defenders is < 1 or > MaximumDefenders)
        {
            throw new ArgumentException("--defenders must be an integer from 1 through 21.");
        }

        return defenders;
    }

    private static int ParseBlockers(string text)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int blockers) ||
            blockers is < 0 or > MaximumBlockers)
        {
            throw new ArgumentException("--blockers must be an integer from 0 through 3.");
        }

        return blockers;
    }

    private static float ParseAngle(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float angle) ||
            !float.IsFinite(angle) || angle is < -90 or > 90)
        {
            throw new ArgumentException("--angle must be a finite number from -90 through 90 degrees.");
        }

        return angle;
    }

    private static float ParseCarrierSpeed(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float speed) ||
            !float.IsFinite(speed) || speed is < 0 or > 1)
        {
            throw new ArgumentException("--carrier-speed must be a finite number from 0 through 1.");
        }

        return speed;
    }

    private static ContactDebug ParseDebug(string text) => text.ToUpperInvariant() switch
    {
        "OFF" => ContactDebug.Off,
        "CONTACT" => ContactDebug.Contact,
        "LOG" => ContactDebug.Log,
        "ALL" => ContactDebug.All,
        _ => throw new ArgumentException("--debug must be off, contact, log or all.")
    };
}

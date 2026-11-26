// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>Optional presentation pages for the M4 committed play.</summary>
internal enum PlayDebug
{
    Off,
    Film,
    Contact,
    Log,
    All
}

internal sealed record PlaySetup(PlayOptions Options, PlayDebug Debug, string PlaysRoot);

/// <summary>
/// Parses the M4 play presentation options. It mirrors the CLI's play defaults and loads the same versioned
/// playbook fixtures; the client never constructs a second authority.
/// </summary>
internal static class PlayOptionsParser
{
    private const string DefaultPlaysRoot = "content/base/plays";
    private const string OffenseSuffix = ".offense.json";
    private const string DefenseSuffix = ".defense.json";

    public static PlaySetup Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < args.Count; index++)
        {
            string option = args[index];
            if (!option.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Unexpected play argument '{option}'.");
            }

            if (option is "--play" or "--play-check")
            {
                continue;
            }

            if (!IsValueOption(option))
            {
                throw new ArgumentException($"Unknown play option '{option}'.");
            }

            if (values.ContainsKey(option))
            {
                throw new ArgumentException($"Play option '{option}' may be specified only once.");
            }

            if (index + 1 == args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Play option '{option}' requires one value.");
            }

            values.Add(option, args[index + 1]);
            index++;
        }

        CoverageShell shell = values.TryGetValue("--shell", out string? shellText)
            ? ParseShell(shellText)
            : CoverageShell.Man;
        string offenseId = values.TryGetValue("--offense", out string? offenseText)
            ? ValidateId(offenseText)
            : "shotgun-slants";
        string defenseId = values.TryGetValue("--defense", out string? defenseText)
            ? ValidateId(defenseText)
            : shell switch
            {
                CoverageShell.Cover2 => "cover2",
                CoverageShell.Cover3 => "cover3",
                _ => "cover1"
            };
        ulong seed = values.TryGetValue("--seed", out string? seedText) ? ParseSeed(seedText) : 42;
        PlayDebug debug = values.TryGetValue("--debug", out string? debugText) ? ParseDebug(debugText) : PlayDebug.Film;
        string root = values.TryGetValue("--plays-root", out string? rootText)
            ? ResolveExplicitRoot(rootText)
            : FindPlaysRoot();

        PlayDefinition offense = Load(root, offenseId, OffenseSuffix);
        PlayDefinition defense = Load(root, defenseId, DefenseSuffix);
        var options = new PlayOptions(offense, defense, shell, seed);
        try
        {
            options.Validate();
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException($"Invalid play options: {error.Message}", error);
        }

        return new PlaySetup(options, debug, root);
    }

    public static bool IsValueOption(string option) => option is
        "--offense" or "--defense" or "--shell" or "--seed" or "--plays-root" or "--debug";

    public static PlayDebug NextDebug(PlayDebug debug) => debug switch
    {
        PlayDebug.Off => PlayDebug.Film,
        PlayDebug.Film => PlayDebug.Contact,
        PlayDebug.Contact => PlayDebug.Log,
        PlayDebug.Log => PlayDebug.All,
        PlayDebug.All => PlayDebug.Off,
        _ => throw new ArgumentOutOfRangeException(nameof(debug))
    };

    public static string Name(PlayDebug debug) => debug switch
    {
        PlayDebug.Off => "Off",
        PlayDebug.Film => "Film",
        PlayDebug.Contact => "Contact",
        PlayDebug.Log => "Log",
        PlayDebug.All => "All",
        _ => throw new ArgumentOutOfRangeException(nameof(debug))
    };

    private static PlayDefinition Load(string root, string id, string suffix)
    {
        string path = Path.Combine(root, id + suffix);
        try
        {
            return PlaybookLoader.LoadFile(path);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"Playbook fixture '{path}' could not be read: {error.Message}", error);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException($"Invalid playbook fixture '{path}': {error.Message}", error);
        }
    }

    private static string ValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Any(static character =>
                !(character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')))
        {
            throw new ArgumentException("Play ids may contain only ASCII letters, digits, '-' and '_'.");
        }

        return id;
    }

    private static ulong ParseSeed(string text) => ulong.TryParse(text, NumberStyles.Integer,
        CultureInfo.InvariantCulture, out ulong seed)
        ? seed
        : throw new ArgumentException("--seed requires an unsigned 64-bit integer.");

    private static CoverageShell ParseShell(string text) => text.ToUpperInvariant() switch
    {
        "MAN" => CoverageShell.Man,
        "COVER2" or "COVER 2" => CoverageShell.Cover2,
        "COVER3" or "COVER 3" => CoverageShell.Cover3,
        _ => throw new ArgumentException("--shell must be man, cover2 or cover3.")
    };

    private static PlayDebug ParseDebug(string text) => text.ToUpperInvariant() switch
    {
        "OFF" => PlayDebug.Off,
        "FILM" => PlayDebug.Film,
        "CONTACT" => PlayDebug.Contact,
        "LOG" => PlayDebug.Log,
        "ALL" => PlayDebug.All,
        _ => throw new ArgumentException("--debug must be off, film, contact, log or all.")
    };

    private static string ResolveExplicitRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("--plays-root requires a directory.");
        }

        string resolved;
        try
        {
            resolved = Path.GetFullPath(root);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"--plays-root is not a valid path: {error.Message}", error);
        }

        if (!Directory.Exists(resolved))
        {
            throw new ArgumentException($"--plays-root directory '{resolved}' does not exist.");
        }

        return resolved;
    }

    /// <summary>
    /// Prefer the repository's content directory, then the client project's relative copy and finally the
    /// build-staged res://assets/plays fallback. The documented launch runs with the repository as cwd.
    /// </summary>
    private static string FindPlaysRoot()
    {
        string cwd = Path.Combine(Directory.GetCurrentDirectory(), DefaultPlaysRoot);
        if (Directory.Exists(cwd))
        {
            return cwd;
        }

        string project = ProjectSettings.GlobalizePath("res://");
        if (!string.IsNullOrWhiteSpace(project))
        {
            string repo = Path.GetFullPath(Path.Combine(project, "..", "..", DefaultPlaysRoot));
            if (Directory.Exists(repo))
            {
                return repo;
            }

            string staged = ProjectSettings.GlobalizePath("res://assets/plays");
            if (Directory.Exists(staged))
            {
                return staged;
            }
        }

        throw new ArgumentException(
            $"No playbook fixtures found. Run from the repository root or stage {DefaultPlaysRoot} into res://assets/plays.");
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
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

/// <summary>
/// One parsed practice session: the first play's authority options plus the pre-snap pools and session bound.
/// </summary>
internal sealed record PlaySetup(
    PlayOptions Options, PlayDebug Debug, string PlaysRoot,
    IReadOnlyList<string> OffensePool, IReadOnlyList<string> DefensePool,
    IReadOnlyDictionary<string, PlayDefinition> OffenseDefinitions,
    IReadOnlyDictionary<string, PlayDefinition> DefenseDefinitions,
    ulong BaseSeed, int MaxPlays)
{
    public GameplayFeelConfig FeelConfig { get; init; } = GameplayFeelConfig.Default;
}

/// <summary>
/// Parses the M4/M5 play presentation options. It mirrors the CLI's play and practice defaults and loads the
/// same versioned playbook fixtures; the client never constructs a second authority.
/// </summary>
internal static class PlayOptionsParser
{
    public static readonly string[] DefaultOffensePool =
        ["shotgun-slants", "shotgun-verticals", "shotgun-levels", "shotgun-mesh",
            "shotgun-qb-draw", "shotgun-qb-sweep", "shotgun-inside-zone", "shotgun-outside-zone"];
    public static readonly string[] DefaultDefensePool = ["cover1", "cover2", "cover3", "cover1-blitz", "cover3-blitz"];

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

            if (option is "--play" or "--play-check" or "--practice-check" or "--auto-qb")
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

        bool explicitShell = values.TryGetValue("--shell", out string? shellText);
        CoverageShell shell = explicitShell ? ParseShell(shellText!) : CoverageShell.Man;
        if (values.ContainsKey("--offense") && values.ContainsKey("--offense-pool"))
        {
            throw new ArgumentException("Specify either --offense or --offense-pool, not both.");
        }

        if (values.ContainsKey("--defense") && values.ContainsKey("--defense-pool"))
        {
            throw new ArgumentException("Specify either --defense or --defense-pool, not both.");
        }

        string[] offensePool = values.TryGetValue("--offense-pool", out string? offensePoolText)
            ? ParsePool(offensePoolText, "--offense-pool")
            : values.TryGetValue("--offense", out string? offenseText)
                ? [ValidateId(offenseText)]
                : DefaultOffensePool;
        string[] defensePool = values.TryGetValue("--defense-pool", out string? defensePoolText)
            ? ParsePool(defensePoolText, "--defense-pool")
            : values.TryGetValue("--defense", out string? defenseText)
                ? [ValidateId(defenseText)]
                : explicitShell
                    ? [DefenseIdFor(shell)]
                    : DefaultDefensePool;
        ulong seed = values.TryGetValue("--seed", out string? seedText) ? ParseSeed(seedText) : 42;
        bool check = args.Contains("--play-check", StringComparer.Ordinal) ||
            args.Contains("--practice-check", StringComparer.Ordinal);
        PlayDebug debug = values.TryGetValue("--debug", out string? debugText) ? ParseDebug(debugText) :
            check ? PlayDebug.Film : PlayDebug.Off;
        int maxPlays = values.TryGetValue("--plays", out string? playsText) ? ParsePlays(playsText) : 0;
        GameplayFeelConfig feel = values.TryGetValue("--feel-config", out string? feelPath)
            ? GameplayFeelConfig.Load(feelPath)
            : GameplayFeelConfig.Default;
        string root = values.TryGetValue("--plays-root", out string? rootText)
            ? ResolveExplicitRoot(rootText)
            : FindPlaysRoot();

        Dictionary<string, PlayDefinition> offenseDefinitions = LoadPool(root, offensePool, offense: true);
        Dictionary<string, PlayDefinition> defenseDefinitions = LoadPool(root, defensePool, offense: false);

        // Keep the opening drills and explicit selections stable. The default interactive session
        // subsequently rotates through the same scrimmage catalog as the exhibition play caller.
        bool defaultOffense = ReferenceEquals(offensePool, DefaultOffensePool);
        bool defaultDefense = ReferenceEquals(defensePool, DefaultDefensePool);
        if (!check && rootText is null && (defaultOffense || defaultDefense))
        {
            var (offenseCatalog, defenseCatalog) = ExhibitionFactory.LoadScrimmagePlaybooks(root, includeCoverageV2: true);
            if (defaultOffense)
            {
                offensePool = ExtendPool(offensePool, offenseDefinitions,
                    offenseCatalog.Where(static play => play.Id is not ("qb-kneel" or "qb-spike")));
            }

            if (defaultDefense)
            {
                defensePool = ExtendPool(defensePool, defenseDefinitions, defenseCatalog);
            }
        }
        PlayDefinition defense = defenseDefinitions[defensePool[0]];
        var options = new PlayOptions(offenseDefinitions[offensePool[0]], defense,
            defense.Shell ?? ShellFor(defensePool[0]), seed,
            ScriptedQuarterback: check || args.Contains("--auto-qb", StringComparer.Ordinal));
        try
        {
            // --hash left|middle|right spots the practice ball on a hash (a midfield full-field scrimmage).
            ScrimmageFieldFormat format = FieldLayout.ParseScrimmageFormat(values.GetValueOrDefault("--format") ?? "pro");
            options = options with
            {
                BallSpotYMeters = FieldLayout.ForScrimmage(format).HashSpotYMeters(
                    values.TryGetValue("--hash", out string? hashText) ? hashText : "middle"),
                FieldFormat = format,
                SkilledMovement = true
            };
            options.Validate();
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException($"Invalid play options: {error.Message}", error);
        }

        return new PlaySetup(options, debug, root, offensePool, defensePool, offenseDefinitions,
            defenseDefinitions, seed, maxPlays)
        { FeelConfig = feel };
    }

    /// <summary>The M5 session derives the coverage shell from the selected defense fixture, like the CLI.</summary>
    public static CoverageShell ShellFor(string defenseId) => defenseId switch
    {
        "cover2" => CoverageShell.Cover2,
        "cover3" or "cover3-blitz" => CoverageShell.Cover3,
        _ => CoverageShell.Man
    };

    public static bool IsValueOption(string option) => option is
        "--offense" or "--defense" or "--shell" or "--seed" or "--plays-root" or "--debug" or
        "--plays" or "--offense-pool" or "--defense-pool" or "--feel-config" or "--hash" or "--format";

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

    private static string[] ExtendPool(string[] defaults, Dictionary<string, PlayDefinition> definitions,
        IEnumerable<PlayDefinition> catalog)
    {
        var ids = new List<string>(defaults);
        foreach (PlayDefinition play in catalog)
        {
            if (definitions.TryAdd(play.Id, play))
            {
                ids.Add(play.Id);
            }
        }

        return [.. ids];
    }

    private static Dictionary<string, PlayDefinition> LoadPool(string root, string[] ids, bool offense)
    {
        var definitions = new Dictionary<string, PlayDefinition>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            if (!definitions.ContainsKey(id))
            {
                definitions.Add(id, Load(root, id, offense ? OffenseSuffix : DefenseSuffix));
            }
        }

        return definitions;
    }

    private static string[] ParsePool(string text, string option)
    {
        string[] ids = text.Split(',');
        if (ids.Length is < 1 or > 32)
        {
            throw new ArgumentException($"{option} needs one to 32 comma-separated play ids.");
        }

        for (int index = 0; index < ids.Length; index++)
        {
            ids[index] = ValidateId(ids[index].Trim());
        }

        return ids;
    }

    private static int ParsePlays(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int plays) && plays is >= 1 and <= 200
            ? plays
            : throw new ArgumentException("--plays requires an integer from 1 to 200.");

    private static string DefenseIdFor(CoverageShell shell) => shell switch
    {
        CoverageShell.Cover2 => "cover2",
        CoverageShell.Cover3 => "cover3",
        _ => "cover1"
    };

    private static PlayDefinition Load(string root, string id, string suffix)
    {
        if (suffix == DefenseSuffix && OpenGridiron.Simulation.Intelligence.Coverage.CoveragePlaybook.Find(id) is { } call)
            return call;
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
    internal static string FindPlaysRoot()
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

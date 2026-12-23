// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// M5 practice-session bookkeeping. It mirrors the CLI practice rotation: play n uses
/// offense[n % count], defense[n % count], seed = base seed + n and the shell declared by the defense fixture.
/// Pre-snap cycling overrides the next selection; the following reset returns to the rotating default.
/// It never constructs or mutates simulation state; the caller owns the authoritative runner.
/// </summary>
internal sealed class PlaySession
{
    private readonly IReadOnlyDictionary<string, PlayDefinition> _offenseDefinitions;
    private readonly IReadOnlyDictionary<string, PlayDefinition> _defenseDefinitions;
    private readonly bool _scriptedQuarterback;
    private readonly float _ballSpotY;
    private readonly ScrimmageFieldFormat _fieldFormat;

    public PlaySession(PlaySetup setup, int? maxPlaysOverride = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        OffensePool = setup.OffensePool;
        DefensePool = setup.DefensePool;
        _offenseDefinitions = setup.OffenseDefinitions;
        _defenseDefinitions = setup.DefenseDefinitions;
        _scriptedQuarterback = setup.Options.ScriptedQuarterback;
        _ballSpotY = setup.Options.BallSpotYMeters;
        _fieldFormat = setup.Options.FieldFormat;
        BaseSeed = setup.BaseSeed;
        MaxPlays = maxPlaysOverride ?? setup.MaxPlays;
        if (OffensePool.Count == 0 || DefensePool.Count == 0 ||
            OffensePool.Any(static id => string.IsNullOrWhiteSpace(id)) ||
            DefensePool.Any(static id => string.IsNullOrWhiteSpace(id)))
        {
            throw new ArgumentException("A practice session needs at least one offense and one defense selection.");
        }
    }

    public IReadOnlyList<string> OffensePool { get; }
    public IReadOnlyList<string> DefensePool { get; }
    public ulong BaseSeed { get; }

    /// <summary>Zero means an unbounded interactive session.</summary>
    public int MaxPlays { get; }

    /// <summary>Zero-based index of the play currently loaded, or -1 before <see cref="Start"/>.</summary>
    public int PlayIndex { get; private set; } = -1;
    public int PlaysCompleted { get; private set; }
    public int OffenseIndex { get; private set; }
    public int DefenseIndex { get; private set; }
    public int SelectionChanges { get; private set; }
    public int PassPlays { get; private set; }
    public int RunPlays { get; private set; }
    public int TotalTicks { get; private set; }
    public int Catches { get; private set; }
    public int Interceptions { get; private set; }
    public int Downs { get; private set; }
    public int Incompletes { get; private set; }
    public int OutOfBounds { get; private set; }
    public int Fumbles { get; private set; }

    public bool Started => PlayIndex >= 0;
    public bool LimitReached => MaxPlays > 0 && PlaysCompleted >= MaxPlays;
    public ulong CurrentSeed => BaseSeed + (ulong)Math.Max(PlayIndex, 0);

    public PlayOptions CurrentOptions
    {
        get
        {
            if (!Started)
            {
                throw new InvalidOperationException("The practice session has not started.");
            }

            return BuildOptions();
        }
    }

    /// <summary>Starts (or restarts) a session at play zero with the default rotation.</summary>
    public PlayOptions Start()
    {
        PlayIndex = 0;
        OffenseIndex = 0;
        DefenseIndex = 0;
        PlaysCompleted = 0;
        SelectionChanges = 0;
        PassPlays = 0;
        RunPlays = 0;
        TotalTicks = 0;
        Catches = 0;
        Interceptions = 0;
        Downs = 0;
        Incompletes = 0;
        OutOfBounds = 0;
        Fumbles = 0;
        return BuildOptions();
    }

    /// <summary>Advances to the next play and restores the pool rotation defaults for its index.</summary>
    public PlayOptions NextPlay()
    {
        if (!Started)
        {
            return Start();
        }

        PlayIndex++;
        OffenseIndex = PlayIndex % OffensePool.Count;
        DefenseIndex = PlayIndex % DefensePool.Count;
        return BuildOptions();
    }

    public void SelectOffense(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        OffenseIndex = Wrap(OffenseIndex + delta, OffensePool.Count);
        SelectionChanges++;
    }

    public void SelectDefense(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        DefenseIndex = Wrap(DefenseIndex + delta, DefensePool.Count);
        SelectionChanges++;
    }

    /// <summary>Records one completed rep for the session summary.</summary>
    public void CompletePlay(PlayOptions options, PlayRepResult result)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(result);
        PlaysCompleted++;
        if (options.Offense.Kind == PlayKind.Run)
        {
            RunPlays++;
        }
        else
        {
            PassPlays++;
        }

        TotalTicks += result.Ticks;
        if (result.Facts.Contains(SimulationEventKind.CatchCompleted))
        {
            Catches++;
        }

        if (result.Facts.Contains(SimulationEventKind.Interception))
        {
            Interceptions++;
        }

        if (result.Facts.Contains(SimulationEventKind.CarrierDowned))
        {
            Downs++;
        }

        if (result.Facts.Contains(SimulationEventKind.CatchFailed) ||
            result.Facts.Contains(SimulationEventKind.PassDefended) ||
            result.Facts.Contains(SimulationEventKind.BallGrounded))
        {
            Incompletes++;
        }

        if (result.Facts.Contains(SimulationEventKind.BallOut))
        {
            OutOfBounds++;
        }

        if (result.Facts.Contains(SimulationEventKind.FumbleForced))
        {
            Fumbles++;
        }
    }

    /// <summary>The default selection index for a play number, used by the headless rotation check.</summary>
    public static int DefaultIndex(int playIndex, int poolCount) => Wrap(playIndex, poolCount);

    private PlayOptions BuildOptions()
    {
        string offenseId = OffensePool[OffenseIndex];
        string defenseId = DefensePool[DefenseIndex];
        if (!_offenseDefinitions.TryGetValue(offenseId, out PlayDefinition? offense) ||
            !_defenseDefinitions.TryGetValue(defenseId, out PlayDefinition? defense))
        {
            throw new ArgumentException(
                $"The selected practice fixtures '{offenseId}' vs '{defenseId}' were not loaded.");
        }

        return new PlayOptions(offense, defense, defense.Shell ?? PlayOptionsParser.ShellFor(defenseId), CurrentSeed,
            _scriptedQuarterback)
        { BallSpotYMeters = _ballSpotY, FieldFormat = _fieldFormat, SkilledMovement = true };
    }

    private static int Wrap(int value, int count) => ((value % count) + count) % count;
}

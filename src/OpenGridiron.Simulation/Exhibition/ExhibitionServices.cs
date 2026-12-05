// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>Pure clock and series calculations. The match host owns their application.</summary>
public interface IGameProgression
{
    GameClockState TickClock(GameClockState clock);
    DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign);
    DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling);
}

/// <summary>One standard four-down series and a 60 Hz regulation game clock.</summary>
public sealed class BaselineGameProgression : IGameProgression
{
    public GameClockState TickClock(GameClockState clock) => clock.Running && clock.RemainingTicks > 0
        ? clock with { RemainingTicks = clock.RemainingTicks - 1, Running = clock.RemainingTicks > 1 }
        : clock;

    public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
        AtSpot(1, yardsFromOwnGoal, MathF.Min(100, yardsFromOwnGoal + 10), attackSign);

    public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling)
    {
        int direction = ruling.PossessionChanged ? -previous.AttackSign : previous.AttackSign;
        float spot = Math.Clamp(ScrimmageSpots.OwnYards(ruling.SpotMeters.X, direction), 0.001f, 99.999f);
        return ruling.PossessionChanged || ruling.FirstDownEarned || ruling.OutcomeKind == PlayOutcomeKind.Touchback
            ? StartSeries(spot, direction)
            : AtSpot(ruling.ReplayDown ? previous.Down : Math.Min(previous.Down + 1, 4), spot,
                previous.LineToGainYardsFromOwnGoal, direction);
    }

    private static DownDistanceState AtSpot(int down, float spot, float target, int direction) =>
        new(down, MathF.Max(0, target - spot), spot, target, target >= 100, direction, false, false);
}

public readonly record struct KickResolutionContext(
    ExhibitionSnapshot Snapshot, TeamSide KickingTeam, int KickingAttackSign, KickIntent Intent, ulong Seed);

/// <summary>Resolves a legal kick deterministically using the supplied state and dedicated seed.</summary>
public interface ISpecialTeamsResolver
{
    KickOutcomeSnapshot Resolve(KickResolutionContext context);
}

/// <summary>Selects a content ID from the supplied legal choices. State and seeds are owned by the match.</summary>
public interface ISituationalAiCoach
{
    string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
        ImmutableArray<string> choices, ulong seed);

    /// <summary>Optionally chooses a kick when an AI-controlled team is ready to snap or kick.</summary>
    KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) => null;

    /// <summary>Optionally chooses a kicked try when a special-teams resolver is available.</summary>
    TryOption SelectTry(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) => TryOption.TwoPoint;

    /// <summary>Optionally requests a team timeout when allowed by the rules.</summary>
    bool ShouldCallTimeout(ExhibitionSnapshot snapshot, TeamSide team) => false;

    /// <summary>Optionally requests legal no-huddle / hurry-up tempo when allowed by the rules.</summary>
    bool ShouldUseHurryUp(ExhibitionSnapshot snapshot, TeamSide team) => false;

    /// <summary>Observes committed public play outcomes for opponent adaptation.</summary>
    void ObserveCommit(ExhibitionCommit commit) { }
}

/// <summary>Official play facts following enforcement, for downstream statistics and film.</summary>
/// <remarks>
/// Play-local player ids are offense slots 1..N followed by defense slots N+1..; when the scrimmage lineups are
/// present, slot <c>i</c> of each lineup is the roster player behind that play-local id. They are empty for
/// special-teams snaps and synthetic fixtures, in which case consumers keep the play-local id.
/// </remarks>
public sealed record ExhibitionPlayCommit(
    TeamSide Offense, DownDistanceState StartingSituation, PlayRuling Ruling,
    ImmutableArray<MatchSnapshot> History, ImmutableArray<SimulationEvent> SimulationEvents, KickOutcomeSnapshot? Kick,
    ImmutableArray<RosterPlayerDefinition> OffenseLineup = default,
    ImmutableArray<RosterPlayerDefinition> DefenseLineup = default);

public sealed record ExhibitionCommit(
    ExhibitionSnapshot Before, ExhibitionSnapshot After, ImmutableArray<ExhibitionEvent> Events,
    ExhibitionPlayCommit? Play);

/// <summary>Read-only observer of authoritative commits. The recorder owns its own aggregation.</summary>
public interface IExhibitionStatsRecorder
{
    void Record(ExhibitionCommit commit);
}

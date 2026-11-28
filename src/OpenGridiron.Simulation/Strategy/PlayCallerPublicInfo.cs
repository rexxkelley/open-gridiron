// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>Offensive personnel grouping as the defense sees it on the field: backs, tight ends and receivers.</summary>
public readonly record struct PersonnelGrouping(int RunningBacks, int TightEnds, int Receivers)
{
    /// <summary>Conventional two-digit code: backs then tight ends (for example 11 or 21).</summary>
    public string Code => string.Create(CultureInfo.InvariantCulture, $"{RunningBacks}{TightEnds}");

    public static PersonnelGrouping FromPlay(PlayDefinition play)
    {
        ArgumentNullException.ThrowIfNull(play);
        int backs = 0;
        int tightEnds = 0;
        int receivers = 0;
        foreach (PlaySlot slot in play.Slots)
        {
            switch (slot.Role)
            {
                case PositionRole.RunningBack or PositionRole.Fullback: backs++; break;
                case PositionRole.TightEnd: tightEnds++; break;
                case PositionRole.Receiver: receivers++; break;
            }
        }

        return new PersonnelGrouping(backs, tightEnds, receivers);
    }
}

/// <summary>What a defensive caller may legally know before choosing a call.</summary>
public enum DefensiveCallContext
{
    /// <summary>The offense has not sent in a call, so no personnel is on the field yet.</summary>
    OffenseHuddling,

    /// <summary>The offensive personnel grouping is visible; the call itself is not.</summary>
    PersonnelOnField,

    /// <summary>A try is being attempted.</summary>
    TryAttempt,

    /// <summary>A kickoff; the receiving unit does not call a scrimmage defense.</summary>
    Kickoff
}

/// <summary>
/// Pre-call public information for the defense. It deliberately carries no play ID, name, formation
/// label or assignment, so a defensive caller can never read the live offensive call through it.
/// </summary>
public sealed record DefensiveCallPublicInfo(DefensiveCallContext Context, PersonnelGrouping? Personnel);

/// <summary>A key player in a previewed lineup with current condition.</summary>
public sealed record KeyPlayerCondition(
    int Slot, PositionRole Role, RosterPlayerDefinition Player, float Stamina, PlayerConditionBand Band, bool Unavailable);

/// <summary>Read-only projections the play caller shows. They never mutate match state.</summary>
public static class PlayCallerPublicInfo
{
    /// <summary>
    /// Builds the information a defensive caller may see. Only the personnel grouping is derived from the
    /// offense's committed selection; the selection's identity never leaves this method.
    /// </summary>
    public static DefensiveCallPublicInfo ForDefense(
        ExhibitionSnapshot snapshot, IReadOnlyDictionary<string, PlayDefinition> offenseBook)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(offenseBook);

        if (snapshot.DownDistance.IsKickoff)
        {
            return new DefensiveCallPublicInfo(DefensiveCallContext.Kickoff, null);
        }

        PersonnelGrouping? personnel = snapshot.SelectedOffensePlayId is { } id &&
            offenseBook.TryGetValue(id, out PlayDefinition? play)
                ? PersonnelGrouping.FromPlay(play)
                : null;

        if (snapshot.DownDistance.IsTryAttempt)
        {
            return new DefensiveCallPublicInfo(DefensiveCallContext.TryAttempt, personnel);
        }

        return personnel is null
            ? new DefensiveCallPublicInfo(DefensiveCallContext.OffenseHuddling, null)
            : new DefensiveCallPublicInfo(DefensiveCallContext.PersonnelOnField, personnel);
    }

    /// <summary>
    /// Picks up to <paramref name="max"/> players whose condition matters most for the previewed call. Offense:
    /// ball carriers, then the quarterback, then route runners by depth, then other skill players. Defense: rushers, then man defenders,
    /// then everyone else. Ties keep ascending slot order.
    /// </summary>
    public static ImmutableArray<KeyPlayerCondition> KeyPlayers(
        DepthChartResolution resolution, TeamConditionSummary? condition, int max = 3)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        PlayDefinition play = resolution.Play;
        PlaySlot[] slots = [.. play.Slots.OrderBy(static s => s.Slot)];
        int count = Math.Min(slots.Length, resolution.Lineup.Length);
        var byId = new Dictionary<int, PlayerConditionSnapshot>();
        if (condition is not null)
        {
            foreach (PlayerConditionSnapshot snapshot in condition.RosterConditions)
            {
                byId[snapshot.PlayerId.Value] = snapshot;
            }
        }

        var ranked = new List<(int Rank, float Depth, int Index)>(count);
        for (int index = 0; index < count; index++)
        {
            PlaySlot slot = slots[index];
            PlayAssignment[] assignments = [.. play.Assignments.Where(a => a.Slot == slot.Slot)];
            int rank;
            float depth = 0f;
            if (resolution.IsOffense)
            {
                if (assignments.Any(static a => a.Kind == AssignmentKind.Carry))
                {
                    rank = 0;
                }
                else if (slot.Role == PositionRole.Quarterback)
                {
                    rank = 1;
                }
                else if (assignments.FirstOrDefault(static a => a.Kind == AssignmentKind.PassRoute) is { } route)
                {
                    rank = 2;
                    depth = route.DepthMeters;
                }
                else if (slot.Eligible || slot.Role is PositionRole.RunningBack or PositionRole.Fullback or
                         PositionRole.TightEnd or PositionRole.Receiver)
                {
                    // Lead blockers and decoys still matter on a run; linemen never fill a key slot.
                    rank = 3;
                }
                else
                {
                    continue;
                }
            }
            else
            {
                rank = assignments.Any(static a => a.Kind == AssignmentKind.Rush) && slot.Role is
                        PositionRole.Linebacker or PositionRole.Cornerback or PositionRole.Safety
                    ? 0
                    : assignments.Any(static a => a.Kind == AssignmentKind.ManCover) ? 1 : 2;
            }

            ranked.Add((rank, depth, index));
        }

        return
        [
            .. ranked
                .OrderBy(static r => r.Rank)
                .ThenByDescending(static r => r.Depth)
                .ThenBy(static r => r.Index)
                .Take(Math.Max(0, max))
                .Select(r =>
                {
                    RosterPlayerDefinition player = resolution.Lineup[r.Index];
                    PlayerConditionSnapshot state = byId.TryGetValue(player.PlayerId.Value, out PlayerConditionSnapshot found)
                        ? found
                        : new PlayerConditionSnapshot(player.PlayerId, 1f, 0f, 0f, 1f, false, null, PlayerConditionBand.Fresh);
                    return new KeyPlayerCondition(slots[r.Index].Slot, slots[r.Index].Role, player,
                        state.Stamina, state.Band, state.IsUnavailable);
                })
        ];
    }
}

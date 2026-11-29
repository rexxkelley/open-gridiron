// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>
/// Single availability rule for a team timeout. The authority admits a timeout only between plays, during play
/// selection or before the snap, and never on a kickoff or try. The play caller renders its timeout control from the
/// same rule so the visible button can never submit an intent the authority rejects.
/// </summary>
public static class ExhibitionTimeouts
{
    public static bool IsAvailable(ExhibitionSnapshot snapshot, TeamSide team)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return IsAvailable(snapshot.Phase, snapshot.DownDistance, snapshot.Score, team);
    }

    public static bool IsAvailable(ExhibitionPhase phase, DownDistanceState down, ScoreState score, TeamSide team)
    {
        if (!Enum.IsDefined(team) || phase is not (
                ExhibitionPhase.BetweenPlays or ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) ||
            down.IsKickoff || down.IsTryAttempt)
        {
            return false;
        }

        int remaining = team == TeamSide.Home ? score.HomeTimeouts : score.AwayTimeouts;
        return remaining > 0;
    }
}

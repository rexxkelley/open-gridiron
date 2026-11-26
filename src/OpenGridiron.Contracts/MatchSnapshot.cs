// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace OpenGridiron.Contracts;

/// <summary>Published state after a complete step, or the initialized state at tick zero.</summary>
public sealed class MatchSnapshot
{
    public MatchSnapshot(MatchId matchId, SimulationTick tick, IReadOnlyList<PlayerSnapshot> players)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(matchId.Value, nameof(matchId));
        ArgumentNullException.ThrowIfNull(players);

        MatchId = matchId;
        Tick = tick;
        Players = players.ToImmutableList();

        var entityIds = new HashSet<EntityId>();
        int lastPlayerId = 0;
        foreach (PlayerSnapshot player in Players)
        {
            if (player is null || player.PlayerId.Value <= lastPlayerId || !entityIds.Add(player.EntityId))
            {
                throw new ArgumentException(
                    "Players must be non-null, sorted by ascending player ID, and unique by player and entity ID.",
                    nameof(players));
            }

            lastPlayerId = player.PlayerId.Value;
        }
    }

    public MatchId MatchId { get; }
    public SimulationTick Tick { get; }
    public IReadOnlyList<PlayerSnapshot> Players { get; }
}

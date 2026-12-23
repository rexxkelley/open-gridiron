// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace OpenGridiron.Contracts;

/// <summary>Published state after a complete step, or the initialized state at tick zero.</summary>
public sealed class MatchSnapshot
{
    public MatchSnapshot(MatchId matchId, SimulationTick tick, IReadOnlyList<PlayerSnapshot> players)
        : this(matchId, tick, players, null)
    {
    }

    [System.Text.Json.Serialization.JsonConstructor]
    public MatchSnapshot(MatchId matchId, SimulationTick tick, IReadOnlyList<PlayerSnapshot> players, PassingSnapshot? passing = null, ContactSnapshot? contact = null, IntelligenceSnapshot? intelligence = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(matchId.Value, nameof(matchId));
        ArgumentNullException.ThrowIfNull(players);

        MatchId = matchId;
        Tick = tick;
        Passing = passing;
        Contact = contact;
        Intelligence = intelligence;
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

        if (passing is not null)
        {
            passing.Ball.Validate();
            if (passing.PhaseStartedTick.Value > tick.Value ||
                passing.ScheduledTransitionTick is { } transition && transition.Value <= tick.Value ||
                passing.Ball.Owner is { } owner && !Players.Any(player => player.PlayerId == owner))
            {
                throw new ArgumentException("The passing state must belong to this committed roster and tick.", nameof(passing));
            }
        }

        contact?.Validate(Players, tick);
        intelligence?.Validate(Players, Tick);
    }

    public MatchId MatchId { get; }
    public SimulationTick Tick { get; }
    public IReadOnlyList<PlayerSnapshot> Players { get; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PassingSnapshot? Passing { get; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ContactSnapshot? Contact { get; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IntelligenceSnapshot? Intelligence { get; }
}

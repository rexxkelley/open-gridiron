// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>Loads the bundled schema-v1 formations for exhibition special situations.</summary>
public static class SpecialTeamsPlaybooks
{
    public static ImmutableArray<PlayDefinition> Load(string playDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playDirectory);

        (string Id, bool IsOffense)[] entries =
        [
            ("kickoff-dynamic", true), ("kickoff-return", false),
            ("punt-standard", true), ("punt-return", false),
            ("field-goal", true), ("field-goal-block", false), ("field-goal-safe", false),
            ("qb-kneel", true), ("qb-spike", true)
        ];

        var plays = ImmutableArray.CreateBuilder<PlayDefinition>(entries.Length);
        foreach ((string id, bool isOffense) in entries)
        {
            string suffix = isOffense ? ".offense.json" : ".defense.json";
            string path = Path.Combine(playDirectory, id + suffix);
            PlayDefinition play = isOffense ? PlaybookLoader.LoadOffenseFile(path) : PlaybookLoader.LoadFile(path);
            if (!string.Equals(play.Id, id, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"The play ID in '{path}' must be '{id}'.");
            }

            plays.Add(play);
        }

        return plays.MoveToImmutable();
    }
}

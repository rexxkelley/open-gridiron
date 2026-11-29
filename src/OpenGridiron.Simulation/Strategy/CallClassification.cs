// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// Read-only labels for what a play call is built to do, for reports and film exports. The labels come from
/// the same classification the situational coach uses and read only the authored play definition.
/// </summary>
public static class CallClassification
{
    /// <summary>The offensive film family and the concept flags, separated by '|'.</summary>
    public static (string Family, string Concepts) Offense(PlayDefinition play)
    {
        (OffenseConcepts concepts, OffenseFamily family) = CallConcepts.ClassifyOffense(play);
        return (family.ToString(), concepts.ToString().Replace(", ", "|", StringComparison.Ordinal));
    }

    /// <summary>The coverage family and the look traits, separated by '|'.</summary>
    public static (string Family, string Look) Defense(PlayDefinition play)
    {
        CoverageLook look = CallConcepts.ClassifyDefense(play);
        var traits = new List<string>(5) { look.Shell.ToString() };
        if (look.Man)
        {
            traits.Add("Man");
        }

        if (look.Blitz)
        {
            traits.Add("Blitz");
        }

        if (look.SimPressure)
        {
            traits.Add("Sim");
        }

        if (look.HeavyBox)
        {
            traits.Add("Heavy");
        }

        return (CallConcepts.FamilyOf(look).ToString(), string.Join('|', traits));
    }
}

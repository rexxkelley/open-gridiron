// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>What a blocker means to do when he gets there.</summary>
public enum BlockStyle
{
    /// <summary>Stay in front of him.</summary>
    Hold,

    /// <summary>Hit a man somebody else is blocking and go.</summary>
    Chip,

    /// <summary>Throw himself at his legs.</summary>
    Cut
}

public enum BackBlockOutcome
{
    /// <summary>On his way down at him.</summary>
    Coming,

    Missed,

    /// <summary>He saw it and stepped round.</summary>
    Avoided,

    /// <summary>He went over the top.</summary>
    Hurdled,

    Stumbled,

    Fell,

    /// <summary>A chip that cost him his start.</summary>
    Slowed,

    /// <summary>A chip that knocked him off his line.</summary>
    Redirected
}

/// <summary>A back's chip or cut on a rusher.</summary>
/// <param name="Side">The side of the rusher he took, seen by the rusher: 1 his left, -1 his right.</param>
/// <param name="AimMeters">Where he expects the rusher to be when he gets there.</param>
public sealed record BackBlockSnapshot(
    PlayerId Back, PlayerId Rusher, BlockStyle Style, BackBlockOutcome Outcome, SimulationTick StartedTick,
    SimulationTick ContactTick, int Side, Vector3 AimMeters)
{
    internal void Validate(SimulationTick tick)
    {
        if (Back.Value <= 0 || Rusher.Value <= 0 || Back == Rusher || Style is not (BlockStyle.Chip or BlockStyle.Cut) ||
            !Enum.IsDefined(Outcome) || StartedTick.Value < 0 || StartedTick.Value > tick.Value ||
            ContactTick.Value < StartedTick.Value || Side is not (1 or -1) || !float.IsFinite(AimMeters.LengthSquared()))
        {
            throw new ArgumentException("A chip or a cut needs two players, a defined outcome and a contact after its start.");
        }
    }
}

/// <summary>What a back who is kept in to protect has made of the rush.</summary>
/// <param name="Threat">The rusher who is his; he may not have seen him yet.</param>
/// <param name="SeenTick">When he sees, or saw, that one coming.</param>
public sealed record BackReadSnapshot(PlayerId Back, PlayerId? Threat, SimulationTick SeenTick)
{
    /// <summary>Nobody is coming for him any more; he is out in his route.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Released { get; init; }

    internal void Validate()
    {
        if (Back.Value <= 0 || Threat is { Value: <= 0 } || Threat == Back || SeenTick.Value < 0)
        {
            throw new ArgumentException("A back's read needs a back and, when there is one, somebody else as the threat.");
        }
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>How a man goes after a ball on the ground.</summary>
public enum RecoveryTechnique
{
    /// <summary>Goes down on top of it.</summary>
    Fall,

    /// <summary>Down on a knee over a ball at his feet.</summary>
    Kneel,

    /// <summary>Feet or hip first, at a ball that is running away from him.</summary>
    Slide,

    /// <summary>Full length, for one he would otherwise not get to.</summary>
    Dive,

    /// <summary>An arm out from where he is, without the speed to dive or the balance to do more.</summary>
    Reach,

    /// <summary>Picks it up and keeps going.</summary>
    Scoop
}

public enum RecoveryPhase
{
    /// <summary>Committed; his hands are not there yet.</summary>
    Going,

    /// <summary>On the ground with a hand on it, and so is somebody else.</summary>
    Contested,

    /// <summary>He has it.</summary>
    Secured,

    /// <summary>He has not.</summary>
    Missed
}

/// <summary>Why a man who went for the ball did not get it.</summary>
public enum RecoveryMiss
{
    None,

    /// <summary>It came off the turf another way than he read it.</summary>
    Bounce,

    /// <summary>He was past it.</summary>
    Overrun,

    /// <summary>Somebody hit him first.</summary>
    Contact,

    /// <summary>He had his hands on it and it got away.</summary>
    Bobble,

    /// <summary>Somebody else had it.</summary>
    Late
}

/// <summary>One man's go at a loose ball.</summary>
/// <param name="HandsTick">When his hands get to where he thinks the ball will be.</param>
/// <param name="Bearing">Radians, world frame: the way he is going at it.</param>
/// <param name="Try">1 for his first go of the play.</param>
/// <param name="AimMeters">Where he thinks the ball will be then.</param>
/// <param name="ReachMeters">From the middle of him to his hands then; longer for a man who comes to a ball with somebody on it.</param>
public sealed record RecoverySnapshot(
    PlayerId Player, RecoveryTechnique Technique, RecoveryPhase Phase, RecoveryMiss Miss,
    SimulationTick StartedTick, SimulationTick HandsTick, float Bearing, int Try, Vector3 AimMeters, float ReachMeters)
{
    /// <summary>He ends on the turf, whether he gets it or not.</summary>
    [JsonIgnore]
    public bool Grounds => Technique is not (RecoveryTechnique.Scoop or RecoveryTechnique.Reach);

    internal void Validate(SimulationTick tick)
    {
        if (Player.Value <= 0 || !Enum.IsDefined(Technique) || !Enum.IsDefined(Phase) || !Enum.IsDefined(Miss) ||
            StartedTick.Value < 0 || StartedTick.Value > tick.Value || HandsTick.Value <= StartedTick.Value ||
            !(ReachMeters is > 0f and < 2f) || !float.IsFinite(Bearing) || !float.IsFinite(AimMeters.LengthSquared()) || Try < 1 || Miss != RecoveryMiss.None != (Phase == RecoveryPhase.Missed))
        {
            throw new ArgumentException("A recovery needs a player, defined states and hands that arrive after he starts.");
        }
    }
}

/// <summary>A ball on the ground that anybody may have, and everybody who has gone for it. In the order they went.</summary>
/// <param name="SinceTick">When it came loose.</param>
/// <param name="DecidedTick">When a ball with more than one man on it will belong to one of them.</param>
public sealed record LooseBallSnapshot(
    SimulationTick SinceTick, IReadOnlyList<RecoverySnapshot> Attempts, SimulationTick? DecidedTick = null)
{
    internal void Validate(SimulationTick tick)
    {
        ArgumentNullException.ThrowIfNull(Attempts);
        if (SinceTick.Value < 0 || SinceTick.Value > tick.Value)
        {
            throw new ArgumentException("A ball cannot have come loose later than now.");
        }

        foreach (RecoverySnapshot attempt in Attempts)
        {
            attempt.Validate(tick);
        }
    }
}

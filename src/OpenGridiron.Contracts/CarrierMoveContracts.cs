// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Ball-carrier moves the authority can start this tick. Burst is the sprint acceleration boost.</summary>
[Flags]
public enum CarrierMoveAvailability
{
    None = 0,
    Burst = 1,
    Juke = 2,
    Spin = 4,
    StiffArm = 8,
    Truck = 16,
    Dive = 32,
    Slide = 64,
    Hurdle = 128
}

/// <summary>Authoritative lifecycle of the carrier's latest move.</summary>
public enum CarrierMoveOutcome
{
    None,

    /// <summary>The move window is open and has not met a tackle attempt yet.</summary>
    Active,

    /// <summary>A juke or spin made the tackler miss.</summary>
    Evaded,

    /// <summary>A stiff-arm or truck broke the tackle attempt.</summary>
    Broke,

    /// <summary>The move met a tackle attempt and lost; the carrier paid a balance penalty.</summary>
    Failed,

    /// <summary>The window closed without a tackle attempt.</summary>
    Expired,

    /// <summary>A dive or slide ended with the carrier giving himself up.</summary>
    GaveUp
}

/// <summary>
/// Published ball-carrier move state. <see cref="Move"/> is the latest carrier move action (a
/// <see cref="ContactActionKind"/> carrier move or <see cref="ContactActionKind.None"/>), started at
/// <see cref="StartedTick"/>; <see cref="Side"/> is -1 (left of travel), 0 or +1 (right of travel). Stamina is in
/// [0, 1]. Presentation animates from this projection and never writes gameplay state.
/// </summary>
public readonly record struct CarrierMoveSnapshot(
    PlayerId Carrier,
    ContactActionKind Move,
    CarrierMoveOutcome Outcome,
    SimulationTick StartedTick,
    float Stamina,
    CarrierMoveAvailability Available,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Side = 0)
{
    internal void Validate(SimulationTick tick)
    {
        if (Carrier.Value <= 0 || !Enum.IsDefined(Outcome) || !Enum.IsDefined(Move) ||
            (Move != ContactActionKind.None && !ContactIntent.IsCarrierMove(Move)) ||
            StartedTick.Value < 0 || StartedTick.Value > tick.Value ||
            !(Stamina is >= 0 and <= 1) || Side is not (-1 or 0 or 1) ||
            ((int)Available & ~255) != 0)
        {
            throw new ArgumentException("A carrier move projection needs a carrier, a defined move and bounded stamina.");
        }
    }
}

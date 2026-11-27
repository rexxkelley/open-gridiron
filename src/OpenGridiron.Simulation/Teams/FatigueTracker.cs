// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Teams;

/// <summary>
/// Deterministic per-player fatigue for one match. Fatigue is a normalized [0, 1] value that a caller
/// accumulates from fixed 60 Hz live-ball ticks and reduces between plays, timeouts, quarter breaks and
/// halftime. It scales movement and contact power down by at most twelve percent so play stays responsive.
/// The tracker owns no clock, randomness or I/O; the authoritative match drives every transition.
/// </summary>
public sealed class FatigueTracker
{
    /// <summary>Largest speed, acceleration or contact-power reduction applied at full fatigue.</summary>
    public const float MaximumPhysicalPenalty = 0.12f;

    private const float BaseLoadPerTick = 0.00035f;
    private const float DistanceLoadPerMeter = 0.0018f;
    private const float SprintLoadPerTick = 0.00025f;
    private const float ContactLoadPerTick = 0.0005f;
    private const float BetweenPlaysRecovery = 0.075f;
    private const float TimeoutRecovery = 0.16f;
    private const float QuarterBreakRecovery = 0.3f;
    private const float HalftimeRecovery = 0.55f;
    private const float MaximumTickDistanceMeters = 5f;
    private const float MaximumTickSpeedMetersPerSecond = 15f;

    private readonly Dictionary<PlayerId, float> _fatigue = [];
    private readonly List<PlayerId> _players = [];

    /// <summary>Number of players with tracked fatigue, including players currently at zero.</summary>
    public int TrackedPlayerCount => _players.Count;

    /// <summary>Returns the player's fatigue, or zero when the player has not been tracked.</summary>
    public float GetFatigue(PlayerId player) =>
        _fatigue.TryGetValue(player, out float fatigue) ? fatigue : 0f;

    /// <summary>Restores or seeds a player's fatigue. Used by match restore and deterministic tooling.</summary>
    public void SetFatigue(PlayerId player, float fatigue)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(player.Value, nameof(player));
        if (!float.IsFinite(fatigue) || fatigue is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(fatigue), "Fatigue must be finite and between zero and one.");
        }

        if (_fatigue.ContainsKey(player))
        {
            _fatigue[player] = fatigue;
            return;
        }

        _fatigue.Add(player, fatigue);
        _players.Add(player);
    }

    /// <summary>
    /// Accumulates load for one live-ball tick. Distance is the player's movement this tick; sprint and
    /// contact add load in proportion to the effort. Invalid or implausible per-tick values are rejected.
    /// </summary>
    public void RecordLiveTick(
        PlayerId player,
        float distanceMeters,
        float speedMetersPerSecond,
        bool sprinting,
        bool contact)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(player.Value, nameof(player));
        if (!float.IsFinite(distanceMeters) || distanceMeters is < 0 or > MaximumTickDistanceMeters)
        {
            throw new ArgumentOutOfRangeException(
                nameof(distanceMeters), "Per-tick distance must be finite and no greater than five meters.");
        }

        if (!float.IsFinite(speedMetersPerSecond) || speedMetersPerSecond is < 0 or > MaximumTickSpeedMetersPerSecond)
        {
            throw new ArgumentOutOfRangeException(
                nameof(speedMetersPerSecond), "Per-tick speed must be finite and no greater than fifteen meters per second.");
        }

        float load = BaseLoadPerTick + (distanceMeters * DistanceLoadPerMeter) +
            (sprinting ? SprintLoadPerTick : 0f) + (contact ? ContactLoadPerTick : 0f);
        ref float current = ref CollectionsMarshal.GetValueRefOrAddDefault(_fatigue, player, out bool exists);
        current = MathF.Min(1f, current + load);
        if (!exists)
        {
            _players.Add(player);
        }
    }

    /// <summary>Recovers a short between-plays rest for every tracked player.</summary>
    public void RecoverBetweenPlays() => Recover(BetweenPlaysRecovery);

    /// <summary>Recovers a charged-team timeout for every tracked player.</summary>
    public void RecoverTimeout() => Recover(TimeoutRecovery);

    /// <summary>Recovers the quarter break for every tracked player.</summary>
    public void RecoverQuarterBreak() => Recover(QuarterBreakRecovery);

    /// <summary>Recovers the halftime break for every tracked player.</summary>
    public void RecoverHalftime() => Recover(HalftimeRecovery);

    /// <summary>Clears all tracked players and fatigue.</summary>
    public void Reset()
    {
        _fatigue.Clear();
        _players.Clear();
    }

    /// <summary>
    /// Returns the smooth movement multiplier for a player. One is fully rested; at full fatigue the
    /// multiplier is <see cref="MaximumPhysicalPenalty"/> below one.
    /// </summary>
    public float PhysicalFactor(PlayerId player)
    {
        float fatigue = GetFatigue(player);
        return 1f - (MaximumPhysicalPenalty * SmoothStep(fatigue));
    }

    /// <summary>Returns physical properties scaled for fatigue without changing identity, mass or size.</summary>
    public PlayerPhysicalProperties ApplyPhysical(PlayerId player, PlayerPhysicalProperties physical)
    {
        ArgumentNullException.ThrowIfNull(physical);
        float factor = PhysicalFactor(player);
        if (factor >= 1f)
        {
            return physical;
        }

        return new PlayerPhysicalProperties(
            physical.MassKilograms,
            physical.MaxSpeedMetersPerSecond * factor,
            physical.MaxSprintSpeedMetersPerSecond * factor,
            physical.AccelerationMetersPerSecondSquared * factor,
            physical.BrakingMetersPerSecondSquared * factor,
            physical.TurnRateRadiansPerSecond,
            physical.HeightMeters,
            physical.GroundTraction);
    }

    /// <summary>Returns contact attributes with strength, grip and carried momentum scaled for fatigue.</summary>
    public ContactAttributes ApplyContact(PlayerId player, ContactAttributes contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        float factor = PhysicalFactor(player);
        if (factor >= 1f)
        {
            return contact;
        }

        return new ContactAttributes(
            Strength: contact.Strength * factor,
            TackleTechnique: contact.TackleTechnique,
            BlockTechnique: contact.BlockTechnique,
            ShedTechnique: contact.ShedTechnique,
            Balance: contact.Balance,
            ContactStability: contact.ContactStability,
            TackleReachMeters: contact.TackleReachMeters,
            Grip: contact.Grip * factor,
            Anticipation: contact.Anticipation,
            BallSecurity: contact.BallSecurity,
            MomentumRetention: contact.MomentumRetention * factor,
            CollisionRadiusMeters: contact.CollisionRadiusMeters);
    }

    private void Recover(float amount)
    {
        foreach (PlayerId player in _players)
        {
            _fatigue[player] = MathF.Max(0f, _fatigue[player] - amount);
        }
    }

    private static float SmoothStep(float value) => value * value * (3f - (2f * value));
}

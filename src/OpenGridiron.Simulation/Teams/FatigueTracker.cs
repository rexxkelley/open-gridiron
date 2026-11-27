// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Teams;

/// <summary>Coarse condition band derived from authoritative fatigue, wear, and availability.</summary>
public enum PlayerConditionBand
{
    Fresh,
    Active,
    Winded,
    Fatigued,
    Exhausted,
    Unavailable
}

/// <summary>Immutable read-only condition projection for one roster player.</summary>
public readonly record struct PlayerConditionSnapshot(
    PlayerId PlayerId,
    float Stamina,
    float Fatigue,
    float Wear,
    float MaxStaminaCeiling,
    bool IsUnavailable,
    string? UnavailableReason,
    PlayerConditionBand Band);

/// <summary>Immutable read-only unit and roster condition summary for one team.</summary>
public sealed record TeamConditionSummary(
    TeamSide Team,
    float AverageStamina,
    float LowestStamina,
    float HighestWear,
    int FatiguedCount,
    int WornCount,
    int UnavailableCount,
    RosterPlayerDefinition? LowestStaminaPlayer,
    PlayerConditionSnapshot? LowestStaminaCondition,
    ImmutableArray<DepthChartSubstitution> ActiveSubstitutions,
    ImmutableArray<PlayerConditionSnapshot> RosterConditions);

/// <summary>
/// Deterministic per-player fatigue, cumulative wear, and availability for one match. Fatigue is a normalized
/// [0, 1] value that accumulates from fixed 60 Hz live-ball ticks and recovers between plays, timeouts,
/// quarter breaks and halftime down to the player's cumulative wear floor. It scales movement and contact power
/// down by at most twelve percent so play stays responsive. The tracker owns no clock, randomness or I/O;
/// the authoritative match drives every transition.
/// </summary>
public sealed class FatigueTracker
{
    /// <summary>Largest speed, acceleration or contact-power reduction applied at full fatigue.</summary>
    public const float MaximumPhysicalPenalty = 0.12f;

    /// <summary>Maximum cumulative game wear floor restricting short-term recovery.</summary>
    public const float MaximumCumulativeWear = 0.25f;

    private const float BaseLoadPerTick = 0.00035f;
    private const float DistanceLoadPerMeter = 0.0018f;
    private const float SprintLoadPerTick = 0.00025f;
    private const float ContactLoadPerTick = 0.0005f;
    private const float BaseWearPerTick = 0.000005f;
    private const float DistanceWearPerMeter = 0.000020f;
    private const float ContactWearPerTick = 0.000045f;
    private const float BetweenPlaysRecovery = 0.075f;
    private const float TimeoutRecovery = 0.16f;
    private const float QuarterBreakRecovery = 0.3f;
    private const float QuarterBreakWearRecoveryFraction = 0.08f;
    private const float HalftimeRecovery = 0.55f;
    private const float HalftimeWearRecoveryFraction = 0.25f;
    private const float MaximumTickDistanceMeters = 5f;
    private const float MaximumTickSpeedMetersPerSecond = 15f;

    private readonly Dictionary<PlayerId, float> _fatigue = [];
    private readonly Dictionary<PlayerId, float> _wear = [];
    private readonly Dictionary<PlayerId, string> _unavailable = [];
    private readonly List<PlayerId> _players = [];

    /// <summary>Number of players with tracked fatigue, including players currently at zero.</summary>
    public int TrackedPlayerCount => _players.Count;

    /// <summary>Returns the player's fatigue, or zero when the player has not been tracked.</summary>
    public float GetFatigue(PlayerId player) =>
        _fatigue.TryGetValue(player, out float fatigue) ? fatigue : 0f;

    /// <summary>Returns the player's normalized stamina [0, 1] (one minus fatigue).</summary>
    public float GetStamina(PlayerId player) =>
        Math.Clamp(1f - GetFatigue(player), 0f, 1f);

    /// <summary>Returns the player's cumulative game wear [0, MaximumCumulativeWear].</summary>
    public float GetWear(PlayerId player) =>
        _wear.TryGetValue(player, out float wear) ? wear : 0f;

    /// <summary>Returns the highest stamina the player can recover to given cumulative wear.</summary>
    public float GetMaxStaminaCeiling(PlayerId player) =>
        Math.Clamp(1f - GetWear(player), 0f, 1f);

    /// <summary>Returns whether the player is currently marked unavailable (e.g., injury).</summary>
    public bool IsUnavailable(PlayerId player, out string? reason) =>
        _unavailable.TryGetValue(player, out reason);

    /// <summary>Returns a full immutable condition snapshot for the player.</summary>
    public PlayerConditionSnapshot GetCondition(PlayerId player, float substitutionThreshold = 0.72f)
    {
        float fatigue = GetFatigue(player);
        float wear = GetWear(player);
        bool unavailable = _unavailable.TryGetValue(player, out string? reason);
        PlayerConditionBand band = unavailable ? PlayerConditionBand.Unavailable
            : fatigue >= 0.90f ? PlayerConditionBand.Exhausted
            : fatigue >= substitutionThreshold ? PlayerConditionBand.Fatigued
            : fatigue >= 0.45f ? PlayerConditionBand.Winded
            : fatigue >= 0.20f ? PlayerConditionBand.Active
            : PlayerConditionBand.Fresh;
        return new PlayerConditionSnapshot(
            player,
            Math.Clamp(1f - fatigue, 0f, 1f),
            fatigue,
            wear,
            Math.Clamp(1f - wear, 0f, 1f),
            unavailable,
            reason,
            band);
    }

    /// <summary>Restores or seeds a player's fatigue. Used by match restore and deterministic tooling.</summary>
    public void SetFatigue(PlayerId player, float fatigue)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(player.Value, nameof(player));
        if (!float.IsFinite(fatigue) || fatigue is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(fatigue), "Fatigue must be finite and between zero and one.");
        }

        if (_wear.TryGetValue(player, out float wear) && wear > fatigue)
        {
            _wear[player] = MathF.Min(MaximumCumulativeWear, fatigue);
        }

        if (_fatigue.ContainsKey(player))
        {
            _fatigue[player] = fatigue;
            return;
        }

        _fatigue.Add(player, fatigue);
        _players.Add(player);
    }

    /// <summary>Seeds cumulative wear in [0, MaximumCumulativeWear] and raises fatigue to at least that floor.</summary>
    public void SetWear(PlayerId player, float wear)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(player.Value, nameof(player));
        if (!float.IsFinite(wear) || wear is < 0 or > MaximumCumulativeWear)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wear), "Wear must be finite and within [0, MaximumCumulativeWear].");
        }

        _wear[player] = wear;
        float currentFatigue = GetFatigue(player);
        if (currentFatigue < wear || !_fatigue.ContainsKey(player))
        {
            SetFatigue(player, MathF.Max(currentFatigue, wear));
        }
    }

    /// <summary>Marks a player unavailable (for example, injury) with a non-empty reason.</summary>
    public void SetUnavailable(PlayerId player, string reason)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(player.Value, nameof(player));
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        _unavailable[player] = reason.Trim();
        if (_fatigue.TryAdd(player, 0f))
        {
            _players.Add(player);
        }
    }

    /// <summary>Restores a previously unavailable player to active availability.</summary>
    public void ClearUnavailable(PlayerId player) => _unavailable.Remove(player);

    /// <summary>
    /// Accumulates load and cumulative wear for one live-ball tick. Distance is the player's movement this tick;
    /// sprint and contact add load in proportion to the effort. Invalid or implausible per-tick values are rejected.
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
        float wearLoad = BaseWearPerTick + (distanceMeters * DistanceWearPerMeter) +
            (contact ? ContactWearPerTick : 0f);
        ref float currentWear = ref CollectionsMarshal.GetValueRefOrAddDefault(_wear, player, out _);
        currentWear = MathF.Min(MaximumCumulativeWear, currentWear + wearLoad);

        ref float current = ref CollectionsMarshal.GetValueRefOrAddDefault(_fatigue, player, out bool exists);
        current = MathF.Min(1f, MathF.Max(currentWear, current + load));
        if (!exists)
        {
            _players.Add(player);
        }
    }

    /// <summary>Recovers a short between-plays rest for every tracked player.</summary>
    public void RecoverBetweenPlays() => Recover(BetweenPlaysRecovery);

    /// <summary>Recovers a charged-team timeout for every tracked player.</summary>
    public void RecoverTimeout() => Recover(TimeoutRecovery);

    /// <summary>Recovers the quarter break for every tracked player, including slight wear relief.</summary>
    public void RecoverQuarterBreak()
    {
        foreach (PlayerId player in _players)
        {
            if (_wear.TryGetValue(player, out float wear))
            {
                _wear[player] = MathF.Max(0f, wear * (1f - QuarterBreakWearRecoveryFraction));
            }
        }

        Recover(QuarterBreakRecovery);
    }

    /// <summary>Recovers the halftime break for every tracked player, including partial wear relief.</summary>
    public void RecoverHalftime()
    {
        foreach (PlayerId player in _players)
        {
            if (_wear.TryGetValue(player, out float wear))
            {
                _wear[player] = MathF.Max(0f, wear * (1f - HalftimeWearRecoveryFraction));
            }
        }

        Recover(HalftimeRecovery);
    }

    /// <summary>Clears all tracked players, fatigue, cumulative wear, and availability overrides.</summary>
    public void Reset()
    {
        _fatigue.Clear();
        _wear.Clear();
        _unavailable.Clear();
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
            float floor = GetWear(player);
            _fatigue[player] = MathF.Max(floor, _fatigue[player] - amount);
        }
    }

    private static float SmoothStep(float value) => value * value * (3f - (2f * value));
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenGridiron.Client;

/// <summary>Local practice controls and presentation tuning. Durations use authority ticks at 60 Hz.</summary>
public sealed record GameplayFeelConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static GameplayFeelConfig Default { get; } = new();

    /// <summary>Radial stick deadzone and the exponent applied to the remaining normalized magnitude.</summary>
    public float StickDeadzone { get; init; } = 0.14f;
    public float StickResponseExponent { get; init; } = 1.35f;
    public float SprintTriggerThreshold { get; init; } = 0.35f;
    public int InputBufferTicks { get; init; } = 11;

    /// <summary>Inclusive release windows. Holding one tick longer than Touch starts a Bullet.</summary>
    public int LobMaxHoldTicks { get; init; } = 5;
    public int TouchMaxHoldTicks { get; init; } = 10;
    public float PassLeadMaxMeters { get; init; } = 2f;
    public bool AutoPocketKeepFacing { get; init; } = true;
    public bool AutoHandoffMesh { get; init; } = true;

    public float FollowDistanceMeters { get; init; } = 16.5f;
    public float FollowPitchDegrees { get; init; } = 26.5f;
    public float PreSnapDistanceMeters { get; init; } = 19.5f;
    public float PreSnapPitchDegrees { get; init; } = 27.5f;
    public float PlayArtPullbackDistanceMeters { get; init; } = 7.5f;
    public float PlayArtPullbackPitchDegrees { get; init; } = 8.5f;
    public float CameraSmoothingHz { get; init; } = 8.5f;
    public bool CameraShakeEnabled { get; init; } = true;
    public float CameraShakeIntensity { get; init; } = 0.75f;

    /// <summary>Audio volumes and feedback intensities use a linear 0–1 scale.</summary>
    public float MasterVolume { get; init; } = 0.85f;
    public float SfxVolume { get; init; } = 0.90f;
    public bool Muted { get; init; }
    public bool HapticsEnabled { get; init; } = true;
    public float HapticsIntensity { get; init; } = 0.80f;

    public bool ShowPreSnapRoutes { get; init; } = true;
    public bool ShowReceiverBadges { get; init; } = true;
    public bool ShowBallLandingReticle { get; init; } = true;
    public bool ShowBlockMatchupMarker { get; init; } = true;
    public bool QuickAdvanceOnPrimary { get; init; } = true;

    /// <summary>
    /// Shows developer/diagnostic HUD readouts (top-left live drive chip and team/QB stat ticker).
    /// Off by default to keep the broadcast frame clean; scoring-drive summaries appear on the GF-04 card.
    /// </summary>
    public bool ShowDeveloperHud { get; init; }

    /// <summary>
    /// Player look (presentation only): shoulder-pad bulk from low-profile (0) to oversized (1), and how strongly
    /// roster size drives the lean-to-lineman body build (0 gives every player the same athletic build).
    /// </summary>
    public float PlayerShoulderPads { get; init; }
    public float PlayerBuildVariety { get; init; } = 1f;

    /// <summary>Feel of tackles, wraps and falls (presentation only).</summary>
    public TackleTuning Tackling { get; init; } = TackleTuning.Default;

    /// <summary>Reads a JSON object with optional overrides. Missing members keep their defaults.</summary>
    public static GameplayFeelConfig Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using FileStream stream = File.OpenRead(path);
            GameplayFeelConfig config = JsonSerializer.Deserialize<GameplayFeelConfig>(stream, JsonOptions)
                ?? throw new ArgumentException("Expected a JSON object.");
            return config.Validate();
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or
                                      ArgumentException or NotSupportedException)
        {
            throw new ArgumentException($"Invalid feel config '{path}': {error.Message}", nameof(path), error);
        }
    }

    internal GameplayFeelConfig Validate()
    {
        InRange(StickDeadzone, 0, 0.95f, nameof(StickDeadzone));
        InRange(StickResponseExponent, 0.25f, 4, nameof(StickResponseExponent));
        InRange(SprintTriggerThreshold, 0.05f, 1, nameof(SprintTriggerThreshold));
        InRange(InputBufferTicks, 1, 60, nameof(InputBufferTicks));
        InRange(LobMaxHoldTicks, 0, 58, nameof(LobMaxHoldTicks));
        InRange(TouchMaxHoldTicks, LobMaxHoldTicks + 1, 59, nameof(TouchMaxHoldTicks));
        InRange(PassLeadMaxMeters, 0, 3.5f, nameof(PassLeadMaxMeters));
        InRange(FollowDistanceMeters, 6, 25, nameof(FollowDistanceMeters));
        InRange(PreSnapDistanceMeters, 6, 25, nameof(PreSnapDistanceMeters));
        InRange(FollowPitchDegrees, 20, 75, nameof(FollowPitchDegrees));
        InRange(PreSnapPitchDegrees, 20, 75, nameof(PreSnapPitchDegrees));
        InRange(PlayArtPullbackDistanceMeters, 0, 18, nameof(PlayArtPullbackDistanceMeters));
        InRange(PlayArtPullbackPitchDegrees, 0, 25, nameof(PlayArtPullbackPitchDegrees));
        InRange(CameraSmoothingHz, 0.1f, 60, nameof(CameraSmoothingHz));
        InRange(CameraShakeIntensity, 0, 1, nameof(CameraShakeIntensity));
        InRange(MasterVolume, 0, 1, nameof(MasterVolume));
        InRange(PlayerShoulderPads, 0, 1, nameof(PlayerShoulderPads));
        InRange(PlayerBuildVariety, 0, 1, nameof(PlayerBuildVariety));
        InRange(SfxVolume, 0, 1, nameof(SfxVolume));
        InRange(HapticsIntensity, 0, 1, nameof(HapticsIntensity));
        ArgumentNullException.ThrowIfNull(Tackling);
        Tackling.Validate();
        return this;
    }

    private static void InRange(float value, float minimum, float maximum, string name)
    {
        if (!(value >= minimum && value <= maximum))
        {
            throw new ArgumentOutOfRangeException(name,
                FormattableString.Invariant($"Must be finite and between {minimum} and {maximum}."));
        }
    }
}

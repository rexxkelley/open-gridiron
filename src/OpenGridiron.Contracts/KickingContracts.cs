// SPDX-License-Identifier: Apache-2.0

using System.Numerics;

namespace OpenGridiron.Contracts;

public enum KickKind { Kickoff, OnsideKick, Punt, FieldGoal, ExtraPoint }

/// <summary>Normalized kicking capabilities.</summary>
public sealed record KickerAttributes(
    float LegStrength = 0.78f, float Accuracy = 0.83f, float Technique = 0.80f, float Consistency = 0.81f)
{
    public static KickerAttributes Reference { get; } = new();
    public static KickerAttributes PunterReference { get; } = new(0.88f, 0.72f, 0.82f, 0.79f);

    public void Validate()
    {
        if (!(LegStrength is >= 0 and <= 1 && Accuracy is >= 0 and <= 1 &&
            Technique is >= 0 and <= 1 && Consistency is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(KickerAttributes));
        }
    }
}

/// <summary>Relative horizontal aim and elevation are in radians.</summary>
public readonly record struct KickIntent(
    KickKind Kind, float Power, float AimOffsetRadians, float ElevationRadians, bool FairCatchSignaled = false)
{
    public bool IsValid() => Enum.IsDefined(Kind) && Power is >= 0 and <= 1 &&
        AimOffsetRadians is >= -MathF.PI and <= MathF.PI && ElevationRadians is >= 0 and <= MathF.PI / 2;
}

public enum KickResultKind
{
    None, Good, MissedWideLeft, MissedWideRight,
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "Short is the football ruling.")]
    Short, Blocked, Touchback35, Touchback20, Returned,
    FairCatch, Downed, OutOfBounds, ShortOfLandingZone, OnsideRecoveredKicking, OnsideRecoveredReceiving
}

public sealed record KickOutcomeSnapshot(
    KickKind Kind, float LaunchSpeedMetersPerSecond, float LaunchAngleRadians, float MaxHeightMeters,
    float HangTimeSeconds, Vector3 LandingSpotMeters, float? GoalpostCrossingYMeters, float? GoalpostCrossingZMeters,
    KickResultKind ResultKind, float ReturnYards, float FinalSpotXMeters);

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>
/// Read-only forecast of one kick's deterministic launch and first landing. It uses the same
/// launch profile, drag and gravity as the committed resolver but omits the seeded strike noise,
/// rush, return and officiating. Presentation may show it as an estimate; it never decides a result.
/// </summary>
public readonly record struct KickPreviewSnapshot(
    float LaunchSpeedMetersPerSecond,
    float LaunchAngleRadians,
    float HangTimeSeconds,
    float MaxHeightMeters,
    Vector3 LandingSpotMeters,
    float CarryMeters,
    float? EndLineCrossingYMeters,
    float? EndLineCrossingZMeters)
{
    public bool IsFinite() =>
        float.IsFinite(LaunchSpeedMetersPerSecond) && float.IsFinite(LaunchAngleRadians) &&
        float.IsFinite(HangTimeSeconds) && float.IsFinite(MaxHeightMeters) &&
        float.IsFinite(LandingSpotMeters.X) && float.IsFinite(LandingSpotMeters.Y) &&
        float.IsFinite(LandingSpotMeters.Z) && float.IsFinite(CarryMeters) &&
        (EndLineCrossingYMeters is not { } y || float.IsFinite(y)) &&
        (EndLineCrossingZMeters is not { } z || float.IsFinite(z));
}

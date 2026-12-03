// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>Measured full-field tuning for the professional-style scrimmage game.</summary>
internal static class ScrimmageCalibration
{
    internal const string ProfileId = "professional-scrimmage-2026-12";
    internal const float ThrowDispersionScale = 2.28f;
    internal const float PressureOnsetMeters = 4.2f;
    internal const float PressureRampMeters = 3.0f;
    internal const float HotReadAwarenessMeters = 3.15f;
    internal const float ShortOpenCatchMissExponent = 2.15f;
    internal const float DeepOpenCatchMissExponent = 1.6f;
    internal const float AfterCatchSprintScale = 0.73f;
    internal const float LongRunSprintScale = 0.85f;
    internal const float LongRunDepthMeters = 7.0f;
}

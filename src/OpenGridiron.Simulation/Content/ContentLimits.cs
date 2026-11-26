// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Simulation.Content;

/// <summary>Bounds for the M0 gameplay manifest and its resources.</summary>
public static class ContentLimits
{
    public const int SupportedSchemaVersion = 1;
    public const int MaximumManifestBytes = 64 * 1024;
    public const int MaximumResourceBytes = 512 * 1024;
    public const int MaximumResources = 4;
    public const int MaximumTeams = 8;
    public const int MaximumPlayers = 64;

    public const int MinimumTickRateHz = 30;
    public const int MaximumTickRateHz = 120;

    public const double MinimumGoalLineDistanceMeters = 60;
    public const double MaximumGoalLineDistanceMeters = 130;
    public const double MinimumEndZoneDepthMeters = 5;
    public const double MaximumEndZoneDepthMeters = 25;
    public const double MinimumFieldWidthMeters = 30;
    public const double MaximumFieldWidthMeters = 70;

    public const double MinimumMassKilograms = 50;
    public const double MaximumMassKilograms = 160;
    public const double MinimumSpeedMetersPerSecond = 3;
    public const double MaximumSpeedMetersPerSecond = 11;
    public const double MaximumSprintSpeedMetersPerSecond = 12.5;
    public const double MinimumAccelerationMetersPerSecondSquared = 1;
    public const double MaximumAccelerationMetersPerSecondSquared = 15;
    public const double MinimumBrakingMetersPerSecondSquared = 1;
    public const double MaximumBrakingMetersPerSecondSquared = 20;
    public const double MinimumTurnRateRadiansPerSecond = 0.5;
    public const double MaximumTurnRateRadiansPerSecond = 15;

    /// <summary>Slack outside the end line and sideline allowed for authored alignment spots.</summary>
    public const double AlignmentMarginMeters = 10;

    internal static readonly string[] AllowedPositions =
    [
        "QB", "RB", "FB", "WR", "TE", "OL", "DL", "LB", "DB", "K", "P"
    ];

    internal static bool IsAllowedPosition(string position) =>
        Array.IndexOf(AllowedPositions, position) >= 0;
}

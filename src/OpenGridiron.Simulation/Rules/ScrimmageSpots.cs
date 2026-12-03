// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Rules;

internal static class ScrimmageSpots
{
    internal static readonly float Goal = (float)FieldDimensions.Reference.GoalLineXMeters;
    internal static readonly float Sideline = (float)FieldDimensions.Reference.SidelineYMeters;
    internal const float Yard = (float)FootballUnits.MetersPerYard;

    /// <summary>Inbound edge of the reference (professional) hash marks; the widest lateral ball spot.</summary>
    internal static readonly float Hash = FieldLayout.Reference.BallSpotHashYMeters;

    /// <summary>
    /// Lateral spot for the next snap: a dead ball between the hashes stays where it is, one outside them goes to the
    /// nearer hash. <paramref name="hash"/> is the inbound-edge offset, so other hash widths can reuse the rule.
    /// </summary>
    internal static float LateralSpot(float deadBallY, float hash) =>
        float.IsFinite(deadBallY) ? Math.Clamp(deadBallY, -hash, hash) : 0f;

    internal static float WorldX(float yardsFromOwnGoal, int attackSign) =>
        (yardsFromOwnGoal - 50f) * Yard * attackSign;

    internal static float OwnYards(float worldX, int attackSign) => 50f + worldX * attackSign / Yard;

    internal static TeamSide Other(TeamSide team) => team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

    internal static TeamSide TeamOf(PlayerSnapshot player, TeamSide offense) =>
        player.TeamId.Value == 1 ? offense : Other(offense);
}

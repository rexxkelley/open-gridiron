// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Rules;

internal static class ScrimmageSpots
{
    internal static readonly float Goal = (float)FieldDimensions.Reference.GoalLineXMeters;
    internal static readonly float Sideline = (float)FieldDimensions.Reference.SidelineYMeters;
    internal const float Yard = (float)FootballUnits.MetersPerYard;

    internal static float WorldX(float yardsFromOwnGoal, int attackSign) =>
        (yardsFromOwnGoal - 50f) * Yard * attackSign;

    internal static float OwnYards(float worldX, int attackSign) => 50f + worldX * attackSign / Yard;

    internal static TeamSide Other(TeamSide team) => team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

    internal static TeamSide TeamOf(PlayerSnapshot player, TeamSide offense) =>
        player.TeamId.Value == 1 ? offense : Other(offense);
}

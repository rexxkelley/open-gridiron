// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// Unit grades for one roster, built from its starters' ratings the way a coordinator reads a scouting report.
/// Each grade is a standardized score against fixed league reference values: 0 is an average unit and ±1 is
/// one reference spread better or worse. Grades compare like units only through <see cref="MatchupEdges"/>.
/// Built once at match start from immutable roster data; it never reads match state.
/// </summary>
/// <param name="PassOffense">Quarterback accuracy and arm with the receivers' hands, tracking and speed.</param>
/// <param name="DeepThreat">Arm strength with the receivers' top-end speed.</param>
/// <param name="RunOffense">The back's speed and balance with the line's run blocking.</param>
/// <param name="PassProtection">The offensive line's block technique and strength.</param>
/// <param name="QuarterbackMobility">The quarterback's sprint speed.</param>
/// <param name="EdgeSpeed">The back's and receivers' speed for perimeter runs.</param>
/// <param name="PassRush">The defensive line's shed technique, strength and get-off speed.</param>
/// <param name="RunDefense">The front's strength and shed with the linebackers' tackling and range.</param>
/// <param name="Coverage">The secondary's speed, reaction and awareness.</param>
/// <param name="DeepCoverage">The secondary's top-end speed.</param>
/// <param name="Pursuit">The linebackers' and secondary's speed to the perimeter.</param>
public sealed record TeamStrengthProfile(
    float PassOffense,
    float DeepThreat,
    float RunOffense,
    float PassProtection,
    float QuarterbackMobility,
    float EdgeSpeed,
    float PassRush,
    float RunDefense,
    float Coverage,
    float DeepCoverage,
    float Pursuit)
{
    public static TeamStrengthProfile FromTeam(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);
        RosterPlayerDefinition[] qb = Starters(team, 1, PositionRole.Quarterback);
        RosterPlayerDefinition[] receivers = Starters(team, 3, PositionRole.Receiver)
            .Concat(Starters(team, 1, PositionRole.TightEnd)).ToArray();
        RosterPlayerDefinition[] back = Starters(team, 1, PositionRole.RunningBack);
        RosterPlayerDefinition[] line = Starters(team, 1, PositionRole.Center)
            .Concat(Starters(team, 2, PositionRole.Guard))
            .Concat(Starters(team, 2, PositionRole.Tackle)).ToArray();
        RosterPlayerDefinition[] front = Starters(team, 2, PositionRole.End)
            .Concat(Starters(team, 2, PositionRole.DefensiveTackle)).ToArray();
        RosterPlayerDefinition[] backers = Starters(team, 3, PositionRole.Linebacker);
        RosterPlayerDefinition[] secondary = Starters(team, 3, PositionRole.Cornerback)
            .Concat(Starters(team, 2, PositionRole.Safety)).ToArray();

        float accuracy = Z(Mean(qb, static p => p.Quarterback.Accuracy), 0.87f, 0.035f);
        float arm = Z(Mean(qb, static p => p.Quarterback.MaximumThrowMetersPerSecond), 31.5f, 2.5f);
        float hands = Z(Mean(receivers, static p => (p.Catch.Hands + p.Catch.Tracking) * 0.5f), 0.9f, 0.02f);
        float receiverSpeed = Z(Mean(receivers, static p => p.Physical.MaxSprintSpeedMetersPerSecond), 9.35f, 0.25f);
        float backSpeed = Z(Mean(back, static p => p.Physical.MaxSprintSpeedMetersPerSecond), 9.1f, 0.2f);
        float backPower = Z(Mean(back, static p => p.Contact.Balance), 0.84f, 0.03f);
        float blocking = Z(Mean(line, static p => (p.Contact.BlockTechnique + p.Contact.Strength) * 0.5f), 0.955f, 0.025f);
        float qbSpeed = Z(Mean(qb, static p => p.Physical.MaxSprintSpeedMetersPerSecond), 8.2f, 0.35f);
        float shed = Z(Mean(front, static p => p.Contact.ShedTechnique), 0.86f, 0.02f);
        float frontStrength = Z(Mean(front, static p => p.Contact.Strength), 0.92f, 0.03f);
        float frontSpeed = Z(Mean(front, static p => p.Physical.MaxSprintSpeedMetersPerSecond), 7.9f, 0.2f);
        float tackling = Z(Mean(backers, static p => p.Contact.TackleTechnique), 0.91f, 0.03f);
        float backerSpeed = Z(Mean(backers, static p => p.Physical.MaxSprintSpeedMetersPerSecond), 8.5f, 0.2f);
        float coverSpeed = Z(Mean(secondary, static p => p.Physical.MaxSprintSpeedMetersPerSecond), 9.5f, 0.25f);
        float coverMind = Z(Mean(secondary, static p => (p.Intelligence.ReactionSpeed + p.Intelligence.Awareness) * 0.5f),
            0.86f, 0.025f);

        return new TeamStrengthProfile(
            PassOffense: Grade(0.35f * accuracy + 0.15f * arm + 0.25f * hands + 0.25f * receiverSpeed),
            DeepThreat: Grade(0.5f * arm + 0.5f * receiverSpeed),
            RunOffense: Grade(0.25f * backSpeed + 0.15f * backPower + 0.6f * blocking),
            PassProtection: Grade(blocking),
            QuarterbackMobility: Grade(qbSpeed),
            EdgeSpeed: Grade(0.6f * backSpeed + 0.4f * receiverSpeed),
            PassRush: Grade(0.5f * shed + 0.25f * frontStrength + 0.25f * frontSpeed),
            RunDefense: Grade(0.2f * frontStrength + 0.2f * shed + 0.35f * tackling + 0.25f * backerSpeed),
            Coverage: Grade(0.45f * coverSpeed + 0.55f * coverMind),
            DeepCoverage: Grade(coverSpeed),
            Pursuit: Grade(0.5f * backerSpeed + 0.5f * coverSpeed));
    }

    /// <summary>Unit-against-unit edges for this team's offense facing <paramref name="defense"/>.</summary>
    public MatchupEdges OffenseAgainst(TeamStrengthProfile defense)
    {
        ArgumentNullException.ThrowIfNull(defense);
        return new MatchupEdges(
            Pass: Edge(PassOffense - defense.Coverage),
            Run: Edge(RunOffense - defense.RunDefense),
            Protection: Edge(PassProtection - defense.PassRush),
            Deep: Edge(DeepThreat - defense.DeepCoverage),
            Perimeter: Edge(EdgeSpeed - defense.Pursuit),
            Mobility: Edge(QuarterbackMobility));
    }

    private static RosterPlayerDefinition[] Starters(TeamDefinition team, int count, PositionRole role) =>
        team.Roster.Where(player => player.PrimaryRole == role)
            .OrderBy(static player => player.DepthOrder)
            .ThenBy(static player => player.PlayerId.Value)
            .Take(count)
            .ToArray();

    private static float Mean(RosterPlayerDefinition[] players, Func<RosterPlayerDefinition, float> rating) =>
        players.Length == 0 ? float.NaN : players.Sum(rating) / players.Length;

    /// <summary>Standard score against a reference mean and spread; a missing unit grades as average.</summary>
    private static float Z(float value, float mean, float spread) =>
        float.IsFinite(value) ? (value - mean) / spread : 0f;

    private static float Grade(float value) => MathF.Round(Math.Clamp(value, -3f, 3f), 4);

    private static float Edge(float value) => Math.Clamp(value, -2f, 2f);
}

/// <summary>
/// Offense-minus-defense unit edges for one matchup, each clamped to ±2 reference spreads. Positive favors
/// the offense.
/// </summary>
public readonly record struct MatchupEdges(
    float Pass, float Run, float Protection, float Deep, float Perimeter, float Mobility);

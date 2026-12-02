// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Exhibition;
using Xunit;

namespace OpenGridiron.Tests.Rules;

/// <summary>
/// D-044 fix 4: a ball that goes dead out of bounds behind a goal line is ruled by the team that provided the
/// impetus (the last possessor). Behind the opponent's goal line it is a touchback for the opponent; behind
/// its own goal line it is a safety. The home offense attacks +X, so its goal line is at -45.72 m.
/// </summary>
public sealed class EndZoneImpetusTests
{
    [Fact]
    public void InterceptionReturnFumbledOutThroughTheOffenseEndZoneIsATouchbackForTheOffense()
    {
        // The defender (team 2, attacking -X) picks the pass off, returns it and fumbles it out of bounds behind
        // the offense's goal line: the defense's own impetus put the ball out behind its opponent's goal line.
        PlayRuling ruling = Rule(-40f, new Vector3(-48f, ScrimmageSpots.Sideline, 0f));

        Assert.Equal(PlayOutcomeKind.Touchback, ruling.OutcomeKind);
        Assert.Equal(TeamSide.Home, ruling.NextPossessionTeam);
        Assert.False(ruling.PossessionChanged);
        Assert.Equal(ScoringKind.None, ruling.ScoringKind);
        Assert.Equal(20f, ScrimmageSpots.OwnYards(ruling.SpotMeters.X, 1), 3);
    }

    [Fact]
    public void InterceptionReturnFumbledOutBehindTheDefenseOwnGoalLineIsASafety()
    {
        PlayRuling ruling = Rule(40f, new Vector3(48f, ScrimmageSpots.Sideline, 0f));

        Assert.Equal(PlayOutcomeKind.Safety, ruling.OutcomeKind);
        Assert.Equal(TeamSide.Home, ruling.ScoringTeam);
        Assert.Equal(2, ruling.PointsAwarded);
    }

    [Fact]
    public void OffenseKeepsTheBallOnATouchbackItDidNotGiveUp()
    {
        PlayRuling ruling = Rule(-40f, new Vector3(-48f, ScrimmageSpots.Sideline, 0f));
        DownDistanceState previous = ExhibitionPolicyFixture.Down(3, spot: 40, lineToGain: 50);

        foreach (IGameProgression progression in
            new IGameProgression[] { new ExhibitionGameProgression(RulesetCatalog.Pro2025), new BaselineGameProgression() })
        {
            DownDistanceState next = progression.NextDown(previous, ruling);
            Assert.Equal(1, next.Down);
            Assert.Equal(1, next.AttackSign);
            Assert.Equal(20f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        }
    }

    private static PlayRuling Rule(float fumbleX, Vector3 deadSpot)
    {
        PlayerSnapshot quarterback = RulesFixture.Player(1, 1, -5f, 0f);
        PlayerSnapshot defender = RulesFixture.Player(12, 2, 10f, 0f);
        PassDiagnostics pass = RulesFixture.Pass(null);
        MatchSnapshot picked = RulesFixture.Frame(2, [quarterback, defender], defender.PlayerId,
            defender.PositionMeters, pass: pass);
        PlayerSnapshot fumbler = RulesFixture.Player(12, 2, fumbleX, 20f);
        MatchSnapshot fumble = RulesFixture.Frame(3, [quarterback, fumbler], null, fumbler.PositionMeters,
            phase: BallPhase.Loose, pass: pass);
        MatchSnapshot dead = RulesFixture.Frame(4, [quarterback, fumbler], null, deadSpot, pass: pass);
        return PlayOfficiating.Rule([picked, fumble, dead],
            [RulesFixture.Event(1, SimulationEventKind.PassReleased, 1),
                RulesFixture.Event(2, SimulationEventKind.Interception, 12),
                RulesFixture.Event(3, SimulationEventKind.FumbleForced, 12),
                RulesFixture.Event(4, SimulationEventKind.BallOut, 12)],
            RulesetCatalog.Pro2025, RulesFixture.Down(), TeamSide.Home, RulesFixture.Clock());
    }
}

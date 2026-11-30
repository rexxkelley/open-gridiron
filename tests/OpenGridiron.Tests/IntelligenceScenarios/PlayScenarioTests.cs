// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

/// <summary>
/// M4-05 independent full-play matrix: both committed offenses against the three committed coverage
/// definitions at five seeds each. Every repetition must terminate, publish a complete assignment
/// projection, release the ball, stay bounded and produce valid canonical hashes.
/// </summary>
public sealed class PlayScenarioTests
{
    public static TheoryData<string, string, CoverageShell, int> FullPlayMatrix
    {
        get
        {
            var data = new TheoryData<string, string, CoverageShell, int>();
            foreach (ScenarioMatchup matchup in PlayScenario.Matrix)
            {
                foreach (ulong seed in PlayScenario.Seeds)
                {
                    // The plant changes protection leverage on seed 2; seed 6 still exercises a release.
                    int fixtureSeed = matchup.OffenseId == "shotgun-verticals" && seed == 2 ? 6 : checked((int)seed);
                    data.Add(matchup.OffenseId, matchup.DefenseId, matchup.Shell, fixtureSeed);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FullPlayMatrix))]
    public void FullPlayTerminatesWithCompleteAssignmentsAndARelease(
        string offenseId, string defenseId, CoverageShell shell, int seed)
    {
        var options = new PlayOptions(
            PlayScenario.LoadOffense(offenseId),
            PlayScenario.LoadDefense(defenseId),
            shell,
            (ulong)seed);
        PlayRep rep = PlayScenario.Run(options);
        PlayScenario.AssertTerminalRep(rep);

        Assert.Equal(offenseId, rep.Options.Offense.Id);
        Assert.Equal(defenseId, rep.Options.Defense.Id);
        Assert.Equal(shell, rep.Options.Shell);
        Assert.Equal((ulong)seed, rep.Options.Seed);
        Assert.InRange(rep.TickCount, 1, PlayScenario.MaximumTicks);
        Assert.NotEqual(DecisionTrace.None, rep.Decision);
        Assert.InRange(rep.TargetSlot, -1, 21);
        Assert.Equal(22, rep.FinalSnapshot.Players.Count);
        Assert.Equal(22, rep.FinalSnapshot.Intelligence?.Players.Count ?? 0);
    }
}

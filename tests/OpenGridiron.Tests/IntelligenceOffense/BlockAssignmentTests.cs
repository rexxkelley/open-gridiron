// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

public sealed class BlockAssignmentTests
{
    [Theory]
    [InlineData(AssignmentKind.PassProtect)]
    [InlineData(AssignmentKind.RunBlock)]
    public void NearbyBlockersCoverDistinctThreatsAndKeepEngagements(AssignmentKind kind)
    {
        PlayDefinition formation = OffensePolicyScenario.OffenseDefinition();
        PlayDefinition offense = formation with
        {
            Assignments = formation.Assignments.Select(assignment => assignment.Slot is 5 or 6
                ? assignment with { Kind = kind }
                : assignment.Kind == AssignmentKind.PassProtect
                    ? assignment with { Kind = AssignmentKind.PassRoute }
                    : assignment).ToArray()
        };
        var defenders = Enumerable.Range(11, 11)
            .ToDictionary(slot => slot, slot => new Vector3(15f, slot, 0f));
        defenders[11] = new Vector3(0.8f, 0.6f, 0f);
        defenders[12] = new Vector3(0.8f, 3.3f, 0f);
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(defense: defenders);

        Span<int> targets = stackalloc int[11];
        OffensePolicy.AssignBlocks(offense, snapshot, targets);
        Assert.Equal(12, targets[5]);
        Assert.Equal(13, targets[6]);
        Assert.Equal(0, targets[7]);

        var engagement = new EngagementSnapshot(new PlayerId(7), new PlayerId(12),
            EngagementLeverage.Neutral, snapshot.Tick);
        var engagedSnapshot = new MatchSnapshot(snapshot.MatchId, snapshot.Tick, snapshot.Players,
            contact: new ContactSnapshot([], [engagement]));

        OffensePolicy.AssignBlocks(offense, engagedSnapshot, targets);
        Assert.Equal(13, targets[5]);
        Assert.Equal(12, targets[6]);
    }
}

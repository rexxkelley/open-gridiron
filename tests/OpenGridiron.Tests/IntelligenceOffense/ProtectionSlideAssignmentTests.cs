// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>
/// Issue #17: a committed protection slide deterministically changes the pass-protection target assignment
/// against a pressure look, while an unadjusted call keeps the baseline pairing.
/// </summary>
public sealed class ProtectionSlideAssignmentTests
{
    [Fact]
    public void SlideChangesPassProtectionTargetsDeterministicallyAgainstPressure()
    {
        PlayDefinition formation = OffensePolicyScenario.OffenseDefinition();
        PlayDefinition offense = formation with
        {
            Assignments = formation.Assignments.Select(assignment => assignment.Slot == 5
                ? assignment
                : new PlayAssignment(assignment.Slot, AssignmentKind.PassRoute, RouteKind.Slant)).ToArray()
        };
        var defenders = Enumerable.Range(11, 11)
            .ToDictionary(slot => slot, slot => new Vector3(18f, slot - 5f, 0f));
        // Two symmetric A-gap threats over the center. The baseline tie breaks to the lower player ID; a slide
        // must deterministically prefer the threat on the called side.
        defenders[11] = new Vector3(0.8f, -1.0f, 0f);
        defenders[12] = new Vector3(0.8f, 1.0f, 0f);
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(defense: defenders);

        Span<int> none = stackalloc int[11];
        Span<int> left = stackalloc int[11];
        Span<int> leftAgain = stackalloc int[11];
        Span<int> right = stackalloc int[11];
        Span<int> center = stackalloc int[11];
        OffensePolicy.AssignBlocks(offense, snapshot, none);
        OffensePolicy.AssignBlocks(offense, snapshot, left, Span<bool>.Empty, Span<DecisionReason>.Empty,
            ProtectionSlide.Left);
        OffensePolicy.AssignBlocks(offense, snapshot, leftAgain, Span<bool>.Empty, Span<DecisionReason>.Empty,
            ProtectionSlide.Left);
        OffensePolicy.AssignBlocks(offense, snapshot, right, Span<bool>.Empty, Span<DecisionReason>.Empty,
            ProtectionSlide.Right);
        OffensePolicy.AssignBlocks(offense, snapshot, center, Span<bool>.Empty, Span<DecisionReason>.Empty,
            ProtectionSlide.Center);

        Assert.Equal(left.ToArray(), leftAgain.ToArray());
        Assert.Equal(12, none[5]);
        Assert.Equal(13, left[5]);
        Assert.Equal(12, right[5]);
        Assert.Equal(12, center[5]);
        Assert.False(left.SequenceEqual(right), "Left and right slides must assign different protection targets.");
    }

    [Fact]
    public void ProtectionSlideIsPartOfPlayIdentityOnlyWhenApplied()
    {
        PlayOptions baseline = OffensePolicyScenario.Options();
        Assert.Equal(PlayDrill.ContentDigest(baseline),
            PlayDrill.ContentDigest(baseline with { ProtectionSlide = ProtectionSlide.None }));
        Assert.NotEqual(PlayDrill.ContentDigest(baseline),
            PlayDrill.ContentDigest(baseline with { ProtectionSlide = ProtectionSlide.Left }));
        Assert.NotEqual(
            PlayDrill.ContentDigest(baseline with { ProtectionSlide = ProtectionSlide.Left }),
            PlayDrill.ContentDigest(baseline with { ProtectionSlide = ProtectionSlide.Right }));
    }

    [Fact]
    public void EveryBlockingAssignmentStaysInsideTheStartingRoster()
    {
        PlayDefinition offense = OffensePolicyScenario.OffenseDefinition();
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot();
        Span<int> targets = stackalloc int[11];
        OffensePolicy.AssignBlocks(offense, snapshot, targets, Span<bool>.Empty, Span<DecisionReason>.Empty,
            ProtectionSlide.Center);
        foreach (int target in targets)
        {
            Assert.InRange(target, 0, 21);
        }
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceDefense;

/// <summary>
/// Issue #20 (OGR-FILM-20): deterministic offensive strength detection, mirrored defensive alignment for eligible
/// calls, legal spacing, assignment integrity, the user's Flip override and fixed-seed consistency.
/// </summary>
public sealed class DefensiveStrengthTests
{
    private const float Tolerance = 1e-5f;

    [Theory]
    [InlineData("qb-spike")]
    [InlineData("singleback-dive")]
    [InlineData("singleback-curl-flat")]
    public void BalancedSetsResolveToTheAuthoredSideWithoutMirroring(string offenseId)
    {
        PlayDefinition offense = PlayScenario.LoadOffense(offenseId);

        Assert.Equal((StrengthSide.Left, StrengthReason.Balanced), DefensiveStrength.Detect(offense));
        // The tie-break never depends on slot order: reversing the authored slot list gives the same call.
        Assert.Equal((StrengthSide.Left, StrengthReason.Balanced), DefensiveStrength.Detect([.. offense.Slots.Reverse()]));
        // A perfectly mirrored balanced set is still balanced and resolves the same way.
        Assert.Equal((StrengthSide.Left, StrengthReason.Balanced), DefensiveStrength.Detect(Mirror(offense)));

        PlayOptions options = new(offense, PlayScenario.LoadDefense("cover3"), CoverageShell.Cover3, 42);
        DefensiveStrengthState state = DefensiveStrength.Resolve(options);
        Assert.False(state.Mirrored);
        AssertDefenseStart(options, PlayScenario.LoadDefense("cover3"), mirrored: false);
    }

    [Fact]
    public void MirroredTwinsFlipTheCallAndReflectEveryZoneAndFrontDefender()
    {
        PlayDefinition twinsLeft = PlayScenario.LoadOffense("shotgun-slants");
        PlayDefinition twinsRight = Mirror(twinsLeft);

        Assert.Equal((StrengthSide.Left, StrengthReason.ReceiverCount), DefensiveStrength.Detect(twinsLeft));
        Assert.Equal((StrengthSide.Right, StrengthReason.ReceiverCount), DefensiveStrength.Detect(twinsRight));

        foreach (string defenseId in new[] { "cover3", "cover2", "base-43-cover2", "base-34-seam-match", "nickel-split-field", "dime-quarters", "cover4-prevent" })
        {
            PlayDefinition defense = PlayScenario.LoadDefense(defenseId);
            var left = new PlayOptions(twinsLeft, defense, defense.Shell ?? CoverageShell.Man, 42);
            var right = left with { Offense = twinsRight };
            Assert.False(DefensiveStrength.Resolve(left).Mirrored);
            Assert.True(DefensiveStrength.Resolve(right).Mirrored);

            Vector3[] leftDefense = DefenseStart(left);
            Vector3[] rightDefense = DefenseStart(right);
            for (int i = 0; i < leftDefense.Length; i++)
            {
                Assert.Equal(leftDefense[i].X, rightDefense[i].X, Tolerance);
                Assert.Equal(-leftDefense[i].Y, rightDefense[i].Y, Tolerance);
            }
        }
    }

    [Theory]
    [InlineData("two-minute-out", StrengthSide.Left, StrengthReason.TightEnd)]
    [InlineData("shotgun-mesh", StrengthSide.Right, StrengthReason.TightEnd)]
    [InlineData("i-form-iso", StrengthSide.Left, StrengthReason.ReceiverCount)]
    [InlineData("strong-i-power", StrengthSide.Left, StrengthReason.ReceiverCount)]
    [InlineData("goal-line-power", StrengthSide.Right, StrengthReason.ReceiverCount)]
    [InlineData("empty-choice", StrengthSide.Left, StrengthReason.ReceiverCount)]
    public void StrongTightEndAndCatalogSetsResolveDeterministically(
        string offenseId, StrengthSide expected, StrengthReason reason)
    {
        PlayDefinition offense = PlayScenario.LoadOffense(offenseId);
        Assert.Equal((expected, reason), DefensiveStrength.Detect(offense));
        Assert.Equal((DefensiveStrength.Opposite(expected), reason), DefensiveStrength.Detect(Mirror(offense)));
    }

    [Fact]
    public void TightEndBreaksAReceiverTieAndOffsetFullbackBreaksATightEndTie()
    {
        // 2x2 with the lone tight end to the right: the tight-end side is strong.
        PlayDefinition mesh = PlayScenario.LoadOffense("shotgun-mesh");
        Assert.Equal((StrengthSide.Right, StrengthReason.TightEnd), DefensiveStrength.Detect(mesh));

        // Balanced two-tight-end spike set with the back moved to an offset fullback alignment on the right.
        PlayDefinition spike = PlayScenario.LoadOffense("qb-spike");
        PlayDefinition offsetFullback = spike with
        {
            Slots = [.. spike.Slots.Select(static slot => slot.Slot == 1
                ? slot with { Role = PositionRole.Fullback, AlignmentMeters = new Vector2(-3.1f, -1.45f) }
                : slot)]
        };
        Assert.Equal((StrengthSide.Right, StrengthReason.OffsetFullback), DefensiveStrength.Detect(offsetFullback));
    }

    [Fact]
    public void RelocatingAReceiverAcrossTheFormationReevaluatesStrengthAndRealignsTheDefense()
    {
        // OpenGridiron has no live pre-snap motion yet; detection reads observed alignment, so a receiver relocated
        // across the formation (the end state of motion) must re-run the same rules and re-align the defense.
        PlayDefinition empty = PlayScenario.LoadOffense("empty-choice");
        PlayDefinition afterMotion = empty with
        {
            Slots = [.. empty.Slots.Select(static slot => slot.Slot == 5
                ? slot with { AlignmentMeters = new Vector2(slot.AlignmentMeters.X, -slot.AlignmentMeters.Y) }
                : slot)]
        };

        Assert.Equal((StrengthSide.Left, StrengthReason.ReceiverCount), DefensiveStrength.Detect(empty));
        Assert.Equal((StrengthSide.Right, StrengthReason.ReceiverCount), DefensiveStrength.Detect(afterMotion));

        PlayDefinition defense = PlayScenario.LoadDefense("dime-quarters");
        var before = new PlayOptions(empty, defense, CoverageShell.Man, 7);
        var after = before with { Offense = afterMotion };
        Vector3[] beforeStart = DefenseStart(before);
        Vector3[] afterStart = DefenseStart(after);
        for (int i = 0; i < beforeStart.Length; i++)
        {
            Assert.Equal(-beforeStart[i].Y, afterStart[i].Y, Tolerance);
        }
    }

    [Fact]
    public void FlipOverrideMirrorsAgainstTheReadAndIsPartOfReplayIdentity()
    {
        PlayDefinition offense = PlayScenario.LoadOffense("qb-spike");
        PlayDefinition defense = PlayScenario.LoadDefense("cover3");
        var auto = new PlayOptions(offense, defense, CoverageShell.Cover3, 42);
        PlayOptions flip = auto with { DefensiveStrengthCall = DefensiveStrengthCall.Flip };

        DefensiveStrengthState flipped = DefensiveStrength.Resolve(flip);
        Assert.Equal(StrengthSide.Left, flipped.Detected);
        Assert.Equal(StrengthSide.Right, flipped.Applied);
        Assert.True(flipped.Mirrored);
        AssertDefenseStart(flip, defense, mirrored: true);

        // Flipping a right-strength read lands back on the authored side.
        PlayOptions meshFlip = flip with { Offense = PlayScenario.LoadOffense("shotgun-mesh") };
        Assert.Equal(StrengthSide.Left, DefensiveStrength.Resolve(meshFlip).Applied);
        Assert.False(DefensiveStrength.Resolve(meshFlip).Mirrored);

        Assert.NotEqual(PlayDrill.ContentDigest(auto), PlayDrill.ContentDigest(flip));
        string autoJson = JsonSerializer.Serialize(auto);
        string flipJson = JsonSerializer.Serialize(flip);
        Assert.DoesNotContain("defensiveStrengthCall", autoJson, StringComparison.Ordinal);
        Assert.Contains("defensiveStrengthCall", flipJson, StringComparison.Ordinal);
        Assert.Equal(DefensiveStrengthCall.Flip, JsonSerializer.Deserialize<PlayOptions>(flipJson)!.DefensiveStrengthCall);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PlayDrill.Create(auto with { DefensiveStrengthCall = (DefensiveStrengthCall)9 }));
    }

    [Fact]
    public void AlignedDefenseIsTheExactReflectedDefinitionTheRunExecutes()
    {
        PlayDefinition offense = PlayScenario.LoadOffense("qb-spike");
        PlayDefinition cover2 = PlayScenario.LoadDefense("cover2");
        var auto = new PlayOptions(offense, cover2, CoverageShell.Cover2, 42);

        Assert.Same(cover2, DefensiveStrength.AlignedDefense(auto));

        var flip = auto with { DefensiveStrengthCall = DefensiveStrengthCall.Flip };
        DefensiveStrengthState state = DefensiveStrength.Resolve(flip);
        Assert.True(state.Mirrored);
        PlayDefinition aligned = DefensiveStrength.AlignedDefense(flip);
        Assert.Equal(cover2.Id, aligned.Id);
        Assert.Equal(cover2.Slots.Count, aligned.Slots.Count);
        Assert.Equal(cover2.Assignments.Count, aligned.Assignments.Count);

        for (int index = 0; index < cover2.Slots.Count; index++)
        {
            Assert.Equal(-cover2.Slots[index].AlignmentMeters.Y, aligned.Slots[index].AlignmentMeters.Y, Tolerance);
        }

        // Assignment kinds, man targets and depths never change; only the zone landmark mirrors across the ball.
        for (int index = 0; index < cover2.Assignments.Count; index++)
        {
            PlayAssignment authored = cover2.Assignments[index];
            PlayAssignment reflected = aligned.Assignments[index];
            Assert.Equal(authored.Slot, reflected.Slot);
            Assert.Equal(authored.Kind, reflected.Kind);
            Assert.Equal(authored.TargetSlot, reflected.TargetSlot);
            Assert.Equal(authored.DepthMeters, reflected.DepthMeters);
            Assert.Equal(-authored.ZoneCenter.Y, reflected.ZoneCenter.Y, Tolerance);
        }
    }

    [Theory]
    [InlineData("field-goal-block")]
    [InlineData("punt-return")]
    [InlineData("kickoff-return")]
    public void SpecialTeamsCallsAreNeverMirrored(string defenseId)
    {
        PlayDefinition defense = PlayScenario.LoadDefense(defenseId);
        Assert.False(DefensiveStrength.IsEligible(defense));
        var options = new PlayOptions(PlayScenario.LoadOffense("shotgun-mesh"), defense, CoverageShell.Man, 42)
        {
            DefensiveStrengthCall = DefensiveStrengthCall.Flip
        };
        DefensiveStrengthState state = DefensiveStrength.Resolve(options);
        Assert.False(state.Eligible);
        Assert.False(state.Mirrored);
        Assert.Same(defense, DefensiveStrength.AlignDefense(options, out _));
    }

    [Fact]
    public void EveryCatalogPairingKeepsAssignmentsLegalSpacingAndManTargets()
    {
        string[] offenses = [.. Directory.GetFiles(PlayScenario.PlaysRoot, "*.offense.json").Order(StringComparer.Ordinal)];
        string[] defenses = [.. Directory.GetFiles(PlayScenario.PlaysRoot, "*.defense.json").Order(StringComparer.Ordinal)];
        Assert.NotEmpty(offenses);
        int mirroredPairs = 0;
        foreach (string offenseFile in offenses)
        {
            PlayDefinition offense = PlaybookLoader.LoadOffenseFile(offenseFile);
            foreach (string defenseFile in defenses)
            {
                PlayDefinition defense = PlaybookLoader.LoadFile(defenseFile);
                foreach (DefensiveStrengthCall call in Enum.GetValues<DefensiveStrengthCall>())
                {
                    var options = new PlayOptions(offense, defense, defense.Shell ?? CoverageShell.Man, 42)
                    {
                        DefensiveStrengthCall = call
                    };
                    PlayDefinition aligned = DefensiveStrength.AlignDefense(options, out DefensiveStrengthState state);
                    string label = $"{offense.Id} vs {defense.Id} ({call})";
                    if (state.Mirrored)
                    {
                        mirroredPairs++;
                    }

                    AssertIntegrity(offense, defense, aligned, state, label);
                }
            }
        }

        Assert.True(mirroredPairs > 0);
    }

    [Fact]
    public void FixedSeedRunsAreIdenticalForMirroredAndFlippedPlays()
    {
        PlayOptions mesh = new(PlayScenario.LoadOffense("shotgun-mesh"), PlayScenario.LoadDefense("cover3"),
            CoverageShell.Cover3, 42);
        PlayOptions flipped = mesh with
        {
            Offense = PlayScenario.LoadOffense("shotgun-slants"),
            DefensiveStrengthCall = DefensiveStrengthCall.Flip
        };
        PlayOptions manMirrored = mesh with { Defense = PlayScenario.LoadDefense("cover1"), Shell = CoverageShell.Man };

        foreach (PlayOptions options in new[] { mesh, flipped, manMirrored })
        {
            Assert.True(DefensiveStrength.Resolve(options).Mirrored, options.Offense.Id + " " + options.Defense.Id);
            PlayRep first = PlayScenario.Run(options);
            PlayRep second = PlayScenario.Run(options);
            Assert.True(first.Ended, PlayScenario.Describe(first));
            Assert.Equal(first.InitialHash, second.InitialHash);
            Assert.Equal(first.FinalHash, second.FinalHash);
            Assert.Equal(first.Ticks.Count, second.Ticks.Count);
        }

        Assert.NotEqual(PlayScenario.Run(mesh with { DefensiveStrengthCall = DefensiveStrengthCall.Flip }).InitialHash,
            PlayScenario.Run(mesh).InitialHash);
    }

    [Fact]
    public void MirroredManDefendersKeepTargetsAndMatchDetachedReceivers()
    {
        PlayDefinition offense = PlayScenario.LoadOffense("shotgun-mesh");
        PlayDefinition defense = PlayScenario.LoadDefense("cover1");
        var options = new PlayOptions(offense, defense, CoverageShell.Man, 42);
        PlayDefinition aligned = DefensiveStrength.AlignDefense(options, out DefensiveStrengthState state);
        Assert.True(state.Mirrored);

        foreach (PlayAssignment assignment in aligned.Assignments.Where(static a => a.Kind == AssignmentKind.ManCover))
        {
            PlayAssignment authored = defense.Assignments.Single(a => a.Slot == assignment.Slot);
            Assert.Equal(authored.TargetSlot, assignment.TargetSlot);
            Vector2 target = offense.Slots.Single(s => s.Slot == assignment.TargetSlot).AlignmentMeters;
            float defenderY = aligned.Slots.Single(s => s.Slot == assignment.Slot).AlignmentMeters.Y;
            float authoredY = defense.Slots.Single(s => s.Slot == assignment.Slot).AlignmentMeters.Y;
            bool detached = MathF.Abs(target.Y) > 5.5f && target.X > -2f;
            Assert.Equal(detached ? target.Y : -authoredY, defenderY, Tolerance);
        }

        // Wideouts and the slot are matched over; the linebacker on the right-side tight end mirrors onto it.
        Assert.Equal(-18f, aligned.Slots.Single(static s => s.Slot == 6).AlignmentMeters.Y, Tolerance);
        Assert.Equal(18f, aligned.Slots.Single(static s => s.Slot == 7).AlignmentMeters.Y, Tolerance);
        Assert.Equal(-4.5f, aligned.Slots.Single(static s => s.Slot == 4).AlignmentMeters.Y, Tolerance);

        // Cover 1 nickel was authored over the slot at +8; the mesh slot is still at +8, so it stays with it.
        Assert.Equal(8f, aligned.Slots.Single(static s => s.Slot == 8).AlignmentMeters.Y, Tolerance);
        // The rush front is reflected toward the tight-end side.
        Assert.Equal(-3.4f, aligned.Slots.Single(static s => s.Slot == 3).AlignmentMeters.Y, Tolerance);
    }

    private static void AssertIntegrity(
        PlayDefinition offense, PlayDefinition authored, PlayDefinition aligned, DefensiveStrengthState state, string label)
    {
        Assert.Equal(authored.Id, aligned.Id);
        Assert.Equal(authored.Shell, aligned.Shell);
        Assert.Equal(authored.Slots.Count, aligned.Slots.Count);
        Assert.Equal(authored.Assignments.Count, aligned.Assignments.Count);
        aligned.Validate();

        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        float authoredMinimum = MinimumSpacing(authored.Slots);
        float alignedMinimum = MinimumSpacing(aligned.Slots);
        Assert.True(alignedMinimum >= MathF.Min(authoredMinimum, DefensiveStrength.MinimumDefenderSpacingMeters) - Tolerance,
            $"{label}: spacing {alignedMinimum} < authored {authoredMinimum}");

        foreach (PlaySlot slot in aligned.Slots)
        {
            PlaySlot source = authored.Slots.Single(s => s.Slot == slot.Slot);
            Assert.Equal(source.Role, slot.Role);
            Assert.Equal(source.Eligible, slot.Eligible);
            // Never closer to the line than authored (no encroachment), always inbounds.
            Assert.True(slot.AlignmentMeters.X >= source.AlignmentMeters.X - Tolerance, label);
            Assert.InRange(slot.AlignmentMeters.Y, -sideline, sideline);
        }

        int travelled = 0;
        foreach (PlayAssignment assignment in aligned.Assignments)
        {
            PlayAssignment source = authored.Assignments.Single(a => a.Slot == assignment.Slot);
            Assert.Equal(source.Kind, assignment.Kind);
            Assert.Equal(source.TargetSlot, assignment.TargetSlot);
            Assert.Equal(source.DepthMeters, assignment.DepthMeters);
            Assert.Equal(source.Route, assignment.Route);
            Assert.Equal(source.ZoneCenter.X, assignment.ZoneCenter.X);
            Assert.Equal(state.Mirrored ? -source.ZoneCenter.Y : source.ZoneCenter.Y, assignment.ZoneCenter.Y);
            if (state.Mirrored && assignment.Kind == AssignmentKind.ManCover && assignment.TargetSlot >= 0)
            {
                Vector2 target = offense.Slots.Single(s => s.Slot == assignment.TargetSlot).AlignmentMeters;
                float defenderY = aligned.Slots.Single(s => s.Slot == assignment.Slot).AlignmentMeters.Y;
                float authoredY = authored.Slots.Single(s => s.Slot == assignment.Slot).AlignmentMeters.Y;
                // Detached receivers are travelled to; backs and tight ends keep the reflected structure.
                bool detached = MathF.Abs(target.Y) > 5.5f && target.X > -2f;
                travelled += detached ? 1 : 0;
                Assert.Equal(detached ? target.Y : -authoredY, defenderY, Tolerance);
            }
        }

        if (!state.Mirrored)
        {
            Assert.Same(authored, aligned);
        }
        else
        {
            // Reflection preserves the box count; only a man defender leaving to match a detached receiver lowers it.
            int before = InBox(authored.Slots);
            int after = InBox(aligned.Slots);
            Assert.True(after <= before && after >= before - travelled, $"{label}: box {before} -> {after}");
        }
    }

    private static int InBox(IReadOnlyList<PlaySlot> slots) =>
        slots.Count(static s => s.AlignmentMeters.X <= 5f && MathF.Abs(s.AlignmentMeters.Y) <= 5f);

    private static float MinimumSpacing(IReadOnlyList<PlaySlot> slots)
    {
        float minimum = float.MaxValue;
        for (int i = 0; i < slots.Count; i++)
        {
            for (int j = i + 1; j < slots.Count; j++)
            {
                minimum = MathF.Min(minimum, Vector2.Distance(slots[i].AlignmentMeters, slots[j].AlignmentMeters));
            }
        }

        return minimum;
    }

    private static void AssertDefenseStart(PlayOptions options, PlayDefinition authored, bool mirrored)
    {
        Vector3[] start = DefenseStart(options);
        PlaySlot[] slots = [.. authored.Slots.OrderBy(static s => s.Slot)];
        for (int i = 0; i < slots.Length; i++)
        {
            Assert.Equal(slots[i].AlignmentMeters.X, start[i].X, Tolerance);
            Assert.Equal(mirrored ? -slots[i].AlignmentMeters.Y : slots[i].AlignmentMeters.Y, start[i].Y, Tolerance);
        }
    }

    private static Vector3[] DefenseStart(PlayOptions options)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        return [.. runner.Snapshot.Players.Where(static p => p.TeamId.Value == 2)
            .OrderBy(static p => p.PlayerId.Value).Select(static p => p.PositionMeters)];
    }

    private static PlayDefinition Mirror(PlayDefinition offense) => offense with
    {
        Slots = [.. offense.Slots.Select(static slot => slot with
        {
            AlignmentMeters = new Vector2(slot.AlignmentMeters.X, -slot.AlignmentMeters.Y)
        })],
        Assignments = [.. offense.Assignments.Select(static assignment => assignment with
        {
            ZoneCenter = new Vector2(assignment.ZoneCenter.X, -assignment.ZoneCenter.Y)
        })]
    };
}

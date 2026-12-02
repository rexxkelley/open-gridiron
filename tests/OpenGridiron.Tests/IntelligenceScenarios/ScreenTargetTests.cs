// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

/// <summary>
/// D-044 fix 7: a designed screen target must be readable in its window. The RB screen's flat is authored to be
/// caught behind the line, so the "has the receiver released past the line" gate must not hide him until the
/// screen has already been rallied to. Mirrors the PlayLab corpus cases (full field, LOS 0, attacking -X).
/// </summary>
public sealed class ScreenTargetTests
{
    [Theory]
    [InlineData(42UL)]
    [InlineData(73UL)]
    [InlineData(199UL)]
    public void RunningBackScreenThrowsToTheRunningBack(ulong seed)
    {
        var options = new PlayOptions(
            PlayScenario.LoadOffense("shotgun-rb-screen"), PlayScenario.LoadDefense("cover1-blitz"),
            Seed: seed, LineOfScrimmageXMeters: 0f, AttackSign: -1, FullField: true);

        PlayRep rep = PlayScenario.Run(options);

        Assert.Equal(1, rep.TargetSlot);
    }
}

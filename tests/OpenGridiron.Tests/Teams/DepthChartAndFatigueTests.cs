// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.Teams;

public sealed class DepthChartAndFatigueTests
{
    private static readonly string[] TeamIds =
    [
        "ironworks-forge", "cascadia-timber", "sunbelt-zephyrs", "harbor-sentinels"
    ];

    private static readonly string[] OffensePlayFiles =
    [
        .. Directory.GetFiles(PlaysDirectory, "*.offense.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal)
            .Select(Path.GetFileName)
            .Select(name => name!)
    ];

    private static readonly string[] DefensePlayFiles =
    [
        .. Directory.GetFiles(PlaysDirectory, "*.defense.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal)
            .Select(Path.GetFileName)
            .Select(name => name!)
    ];

    public static IEnumerable<object[]> OffensePlayCases()
    {
        foreach (string team in TeamIds)
        {
            foreach (string play in OffensePlayFiles)
            {
                yield return [team, play];
            }
        }
    }

    public static IEnumerable<object[]> DefensePlayCases()
    {
        foreach (string team in TeamIds)
        {
            foreach (string play in DefensePlayFiles)
            {
                yield return [team, play];
            }
        }
    }

    [Theory]
    [MemberData(nameof(OffensePlayCases))]
    public void EveryOffensePlayResolvesElevenValidOverrides(string teamId, string playFile)
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get(teamId);
        PlayDefinition offense = LoadOffense(playFile);
        DepthChartResolution resolution = DepthChartResolver.ResolveOffense(team, offense);

        Assert.Equal(11, resolution.Lineup.Length);
        Assert.Equal(11, resolution.AbilityOverrides.Length);
        Assert.Equal(0, resolution.SlotOffset);
        Assert.Equal(
            Enumerable.Range(0, 11).ToArray(),
            resolution.AbilityOverrides.Select(entry => entry.Slot).ToArray());
        Assert.Equal(11, resolution.Lineup.Select(player => player.PlayerId).Distinct().Count());
        PlaySlot[] slots = [.. offense.Slots.OrderBy(slot => slot.Slot)];
        for (int index = 0; index < slots.Length; index++)
        {
            AssertRoleCompatible(slots[index].Role, resolution.Lineup[index].PrimaryRole);
        }

        Assert.All(resolution.AbilityOverrides, entry =>
        {
            entry.Validate();
            Assert.NotNull(entry.Physical);
            Assert.NotNull(entry.Contact);
            Assert.NotNull(entry.Catch);
            Assert.NotNull(entry.Quarterback);
            Assert.NotNull(entry.Intelligence);
        });
        int quarterbackIndex = Array.FindIndex(slots, slot => slot.Role == PositionRole.Quarterback);
        Assert.True(quarterbackIndex >= 0, "Every checked-in offense has one quarterback slot.");
        Assert.NotNull(resolution.AbilityOverrides[quarterbackIndex].Quarterback);
        Assert.Equal(resolution.KickerPlayer.Kicker, resolution.Kicker);
        Assert.Equal(resolution.PunterPlayer.Kicker, resolution.Punter);
        Assert.NotEqual(resolution.KickerPlayer.PlayerId, resolution.PunterPlayer.PlayerId);
    }

    [Theory]
    [MemberData(nameof(DefensePlayCases))]
    public void EveryDefensePlayResolvesElevenValidOverrides(string teamId, string playFile)
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get(teamId);
        PlayDefinition defense = LoadDefense(playFile);
        DepthChartResolution resolution = DepthChartResolver.ResolveDefense(team, defense);

        Assert.Equal(11, resolution.Lineup.Length);
        Assert.Equal(11, resolution.AbilityOverrides.Length);
        Assert.Equal(11, resolution.SlotOffset);
        Assert.Equal(
            Enumerable.Range(11, 11).ToArray(),
            resolution.AbilityOverrides.Select(entry => entry.Slot).ToArray());
        Assert.Equal(11, resolution.Lineup.Select(player => player.PlayerId).Distinct().Count());
        PlaySlot[] slots = [.. defense.Slots.OrderBy(slot => slot.Slot)];
        for (int index = 0; index < slots.Length; index++)
        {
            AssertRoleCompatible(slots[index].Role, resolution.Lineup[index].PrimaryRole);
        }

        Assert.All(resolution.AbilityOverrides, entry =>
        {
            entry.Validate();
            Assert.NotNull(entry.Physical);
            Assert.NotNull(entry.Contact);
            Assert.NotNull(entry.Catch);
            Assert.NotNull(entry.Quarterback);
            Assert.NotNull(entry.Intelligence);
        });
    }

    [Fact]
    public void EveryPlayPairProducesTwentyTwoValidOverrides()
    {
        TeamCatalog catalog = TeamTestSupport.LoadDefault();
        PlayDefinition[] offenses = [.. OffensePlayFiles.Select(LoadOffense)];
        PlayDefinition[] defenses = [.. DefensePlayFiles.Select(LoadDefense)];
        foreach (TeamDefinition team in catalog.Teams)
        {
            foreach (PlayDefinition offense in offenses)
            {
                foreach (PlayDefinition defense in defenses)
                {
                    DepthChartMatchup matchup = DepthChartResolver.ResolveMatchup(team, offense, team, defense);
                    Assert.Equal(22, matchup.AbilityOverrides.Length);
                    Assert.Equal(
                        Enumerable.Range(0, 22).ToArray(),
                        matchup.AbilityOverrides.Select(entry => entry.Slot).ToArray());
                    Assert.All(matchup.AbilityOverrides, entry => entry.Validate());
                    var options = new PlayOptions(
                        offense, defense, CoverageShell.Man, 42, true, matchup.AbilityOverrides);
                    options.Validate();
                }
            }
        }
    }

    [Fact]
    public void AbilityOverridesAreConsumedByIntelligenceResolution()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("ironworks-forge");
        PlayDefinition offense = LoadOffense("shotgun-verticals.offense.json");
        PlayDefinition defense = LoadDefense("cover3.defense.json");
        DepthChartMatchup matchup = DepthChartResolver.ResolveMatchup(team, offense, team, defense);
        var options = new PlayOptions(offense, defense, CoverageShell.Man, 42, true, matchup.AbilityOverrides);
        var resolved = RoleAbilityProfiles.Resolve(options);
        RosterPlayerDefinition quarterback = team.Roster
            .Where(player => player.PrimaryRole == PositionRole.Quarterback)
            .OrderBy(player => player.DepthOrder)
            .First();

        Assert.Equal(22, resolved.Slots.Length);
        Assert.Equal(quarterback.Physical.MaxSpeedMetersPerSecond, resolved.Physicals[0].MaxSpeedMetersPerSecond, 4);
        Assert.Equal(quarterback.Quarterback, resolved.Quarterback);
        Assert.Equal(quarterback.Intelligence, resolved.Intelligence[0]);
    }

    [Theory]
    [InlineData("ironworks-forge")]
    [InlineData("cascadia-timber")]
    [InlineData("sunbelt-zephyrs")]
    [InlineData("harbor-sentinels")]
    public void ActiveKickerAndPunterAreExtractedFromTheRoster(string teamId)
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get(teamId);
        DepthChartResolution resolution = DepthChartResolver.ResolveOffense(
            team, LoadOffense("shotgun-slants.offense.json"));
        RosterPlayerDefinition kicker = DepthChartResolver.SelectKickerPlayer(team);
        RosterPlayerDefinition punter = DepthChartResolver.SelectPunterPlayer(team);

        Assert.Equal(kicker.PlayerId, resolution.KickerPlayer.PlayerId);
        Assert.Equal(punter.PlayerId, resolution.PunterPlayer.PlayerId);
        Assert.Equal(kicker.Kicker, resolution.Kicker);
        Assert.Equal(punter.Kicker, resolution.Punter);
        Assert.True(resolution.Kicker.Accuracy > resolution.Kicker.LegStrength);
        Assert.True(resolution.Punter.LegStrength > resolution.Punter.Accuracy);
        Assert.NotEqual(kicker.PlayerId, punter.PlayerId);
    }

    [Fact]
    public void FatiguedStarterIsReplacedByTheNextDepthChartPlayer()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("ironworks-forge");
        RosterPlayerDefinition[] quarterbacks =
        [
            .. team.Roster
                .Where(player => player.PrimaryRole == PositionRole.Quarterback)
                .OrderBy(player => player.DepthOrder)
        ];
        PlayDefinition offense = LoadOffense("shotgun-slants.offense.json");
        int quarterbackIndex = OffenseQuarterbackIndex(offense);
        var fatigue = new FatigueTracker();
        fatigue.SetFatigue(quarterbacks[0].PlayerId, 0.95f);

        DepthChartResolution tired = DepthChartResolver.ResolveOffense(team, offense, fatigue);
        Assert.Equal(quarterbacks[1].PlayerId, tired.Lineup[quarterbackIndex].PlayerId);
        Assert.Equal(quarterbacks[1].Quarterback, tired.AbilityOverrides[quarterbackIndex].Quarterback);

        fatigue.SetFatigue(quarterbacks[0].PlayerId, 0f);
        DepthChartResolution rested = DepthChartResolver.ResolveOffense(team, offense, fatigue);
        Assert.Equal(quarterbacks[0].PlayerId, rested.Lineup[quarterbackIndex].PlayerId);
    }

    [Fact]
    public void SubstitutionThresholdIsConfigurable()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("ironworks-forge");
        RosterPlayerDefinition[] quarterbacks =
        [
            .. team.Roster
                .Where(player => player.PrimaryRole == PositionRole.Quarterback)
                .OrderBy(player => player.DepthOrder)
        ];
        PlayDefinition offense = LoadOffense("shotgun-slants.offense.json");
        int quarterbackIndex = OffenseQuarterbackIndex(offense);
        var fatigue = new FatigueTracker();
        fatigue.SetFatigue(quarterbacks[0].PlayerId, 0.6f);

        DepthChartResolution normal = DepthChartResolver.ResolveOffense(team, offense, fatigue);
        DepthChartResolution aggressive = DepthChartResolver.ResolveOffense(
            team, offense, fatigue, new DepthChartOptions(0.5f));
        Assert.Equal(quarterbacks[0].PlayerId, normal.Lineup[quarterbackIndex].PlayerId);
        Assert.Equal(quarterbacks[1].PlayerId, aggressive.Lineup[quarterbackIndex].PlayerId);
    }

    [Fact]
    public void FatiguedReceiverGroupPromotesFreshBackupsWithoutDuplicates()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("ironworks-forge");
        RosterPlayerDefinition[] receivers =
        [
            .. team.Roster
                .Where(player => player.PrimaryRole == PositionRole.Receiver)
                .OrderBy(player => player.DepthOrder)
        ];
        var fatigue = new FatigueTracker();
        fatigue.SetFatigue(receivers[0].PlayerId, 0.9f);
        DepthChartResolution resolution = DepthChartResolver.ResolveOffense(
            team, LoadOffense("shotgun-slants.offense.json"), fatigue);

        HashSet<PlayerId> selected =
        [
            .. resolution.Lineup
                .Where(player => player.PrimaryRole == PositionRole.Receiver)
                .Select(player => player.PlayerId)
        ];
        Assert.Equal(3, selected.Count);
        Assert.DoesNotContain(receivers[0].PlayerId, selected);
        Assert.Contains(receivers[1].PlayerId, selected);
        Assert.Contains(receivers[2].PlayerId, selected);
        Assert.Contains(receivers[3].PlayerId, selected);
    }

    [Fact]
    public void FullyFatiguedRoleUsesTheMostRestedAvailablePlayer()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("ironworks-forge");
        RosterPlayerDefinition[] quarterbacks =
        [
            .. team.Roster
                .Where(player => player.PrimaryRole == PositionRole.Quarterback)
                .OrderBy(player => player.DepthOrder)
        ];
        PlayDefinition offense = LoadOffense("shotgun-slants.offense.json");
        int quarterbackIndex = OffenseQuarterbackIndex(offense);
        var fatigue = new FatigueTracker();
        fatigue.SetFatigue(quarterbacks[0].PlayerId, 1f);
        fatigue.SetFatigue(quarterbacks[1].PlayerId, 0.9f);

        DepthChartResolution resolution = DepthChartResolver.ResolveOffense(team, offense, fatigue);
        Assert.Equal(quarterbacks[1].PlayerId, resolution.Lineup[quarterbackIndex].PlayerId);
    }

    [Fact]
    public void FatigueReducesTheResolvedMovementOverride()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("harbor-sentinels");
        PlayDefinition offense = LoadOffense("shotgun-levels.offense.json");
        RosterPlayerDefinition quarterback = team.Roster
            .Where(player => player.PrimaryRole == PositionRole.Quarterback)
            .OrderBy(player => player.DepthOrder)
            .First();
        var fatigue = new FatigueTracker();
        DepthChartResolution fresh = DepthChartResolver.ResolveOffense(team, offense, fatigue);
        fatigue.SetFatigue(quarterback.PlayerId, 1f);
        DepthChartResolution tired = DepthChartResolver.ResolveOffense(team, offense, fatigue);

        Assert.NotNull(fresh.AbilityOverrides[0].Physical);
        Assert.NotNull(tired.AbilityOverrides[0].Physical);
        Assert.True(
            tired.AbilityOverrides[0].Physical!.MaxSpeedMetersPerSecond <
            fresh.AbilityOverrides[0].Physical!.MaxSpeedMetersPerSecond);
        Assert.True(
            tired.AbilityOverrides[0].Contact!.Strength < fresh.AbilityOverrides[0].Contact!.Strength);
    }

    [Fact]
    public void InvalidFatigueInputsAreRejected()
    {
        var fatigue = new FatigueTracker();
        var player = new PlayerId(7);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => fatigue.RecordLiveTick(default, 0.1f, 1f, false, false));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => fatigue.RecordLiveTick(player, -0.1f, 1f, false, false));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => fatigue.RecordLiveTick(player, 0.1f, float.NaN, false, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => fatigue.SetFatigue(player, 1.01f));
        Assert.Throws<ArgumentOutOfRangeException>(() => fatigue.SetFatigue(player, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => fatigue.SetFatigue(default, 0.5f));
    }

    private static PlayDefinition LoadOffense(string fileName) =>
        PlaybookLoader.LoadOffenseFile(Path.Combine(PlaysDirectory, fileName));

    private static PlayDefinition LoadDefense(string fileName) =>
        PlaybookLoader.LoadFile(Path.Combine(PlaysDirectory, fileName));

    private static int OffenseQuarterbackIndex(PlayDefinition offense)
    {
        PlaySlot[] slots = [.. offense.Slots.OrderBy(slot => slot.Slot)];
        return Array.FindIndex(slots, slot => slot.Role == PositionRole.Quarterback);
    }

    private static void AssertRoleCompatible(PositionRole slotRole, PositionRole playerRole)
    {
        if (slotRole == playerRole)
        {
            return;
        }

        bool allowed = (slotRole, playerRole) switch
        {
            (PositionRole.Fullback, PositionRole.RunningBack) => true,
            (PositionRole.TightEnd, PositionRole.Tackle) => true,
            (PositionRole.TightEnd, PositionRole.Guard) => true,
            (PositionRole.Linebacker, PositionRole.Safety) => true,
            (PositionRole.Linebacker, PositionRole.Cornerback) => true,
            _ => false
        };
        Assert.True(allowed, $"A {slotRole} slot may not be filled by a {playerRole}.");
    }

    private static string PlaysDirectory => Path.Combine(TeamTestSupport.RepositoryRoot, "content", "base", "plays");
}

public sealed class FatigueTrackerTests
{
    [Fact]
    public void LiveTicksAccumulateLoadAndSaturateAtOne()
    {
        var fatigue = new FatigueTracker();
        var player = new PlayerId(42);
        Assert.Equal(0f, fatigue.GetFatigue(player));
        for (int i = 0; i < 120; i++)
        {
            fatigue.RecordLiveTick(player, 0.12f, 7.2f, sprinting: true, contact: false);
        }

        float sprintFatigue = fatigue.GetFatigue(player);
        Assert.InRange(sprintFatigue, 0.01f, 1f);

        fatigue.Reset();
        for (int i = 0; i < 120; i++)
        {
            fatigue.RecordLiveTick(player, 0.12f, 7.2f, sprinting: false, contact: false);
        }

        Assert.True(sprintFatigue > fatigue.GetFatigue(player));
        Assert.Equal(1, fatigue.TrackedPlayerCount);

        for (int i = 0; i < 5000; i++)
        {
            fatigue.RecordLiveTick(player, 0.12f, 7.2f, sprinting: true, contact: true);
        }

        Assert.Equal(1f, fatigue.GetFatigue(player));
    }

    [Fact]
    public void RecoveryStepsRestoreProgressivelyMoreEnergy()
    {
        var fatigue = new FatigueTracker();
        var player = new PlayerId(42);
        fatigue.SetFatigue(player, 1f);
        fatigue.RecoverBetweenPlays();
        float betweenPlays = fatigue.GetFatigue(player);
        fatigue.SetFatigue(player, 1f);
        fatigue.RecoverTimeout();
        float timeout = fatigue.GetFatigue(player);
        fatigue.SetFatigue(player, 1f);
        fatigue.RecoverQuarterBreak();
        float quarter = fatigue.GetFatigue(player);
        fatigue.SetFatigue(player, 1f);
        fatigue.RecoverHalftime();
        float halftime = fatigue.GetFatigue(player);

        Assert.True(betweenPlays > timeout);
        Assert.True(timeout > quarter);
        Assert.True(quarter > halftime);
        Assert.InRange(halftime, 0f, 1f);

        fatigue.SetFatigue(player, 0.2f);
        fatigue.RecoverHalftime();
        Assert.Equal(0f, fatigue.GetFatigue(player));
    }

    [Fact]
    public void PhysicalPenaltyIsSmoothAndBoundedAtTwelvePercent()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("harbor-sentinels");
        RosterPlayerDefinition player = team.Roster.First();
        var fatigue = new FatigueTracker();
        Assert.Equal(1f, fatigue.PhysicalFactor(player.PlayerId), 6);
        Assert.Same(player.Physical, fatigue.ApplyPhysical(player.PlayerId, player.Physical));
        Assert.Same(player.Contact, fatigue.ApplyContact(player.PlayerId, player.Contact));

        fatigue.SetFatigue(player.PlayerId, 0.5f);
        float half = fatigue.PhysicalFactor(player.PlayerId);
        fatigue.SetFatigue(player.PlayerId, 1f);
        float full = fatigue.PhysicalFactor(player.PlayerId);
        Assert.InRange(half, 1f - FatigueTracker.MaximumPhysicalPenalty, 1f);
        Assert.Equal(1f - FatigueTracker.MaximumPhysicalPenalty, full, 6);
        Assert.True(half > full);

        PlayerPhysicalProperties physical = fatigue.ApplyPhysical(player.PlayerId, player.Physical);
        ContactAttributes contact = fatigue.ApplyContact(player.PlayerId, player.Contact);
        Assert.True(physical.MaxSpeedMetersPerSecond < player.Physical.MaxSpeedMetersPerSecond);
        Assert.True(physical.MaxSprintSpeedMetersPerSecond >= physical.MaxSpeedMetersPerSecond);
        Assert.Equal(
            player.Physical.MaxSpeedMetersPerSecond * full,
            physical.MaxSpeedMetersPerSecond,
            5);
        Assert.True(contact.Strength < player.Contact.Strength);
        Assert.Equal(player.Contact.TackleTechnique, contact.TackleTechnique, 6);
    }

    [Fact]
    public void ResetAndUntrackedPlayersStartFresh()
    {
        var fatigue = new FatigueTracker();
        var player = new PlayerId(3);
        fatigue.SetFatigue(player, 0.75f);
        Assert.Equal(1, fatigue.TrackedPlayerCount);
        Assert.Equal(0.75f, fatigue.GetFatigue(player), 6);
        Assert.Equal(0f, fatigue.GetFatigue(new PlayerId(999)));
        Assert.Equal(1f, fatigue.PhysicalFactor(new PlayerId(999)), 6);
        fatigue.Reset();
        Assert.Equal(0, fatigue.TrackedPlayerCount);
        Assert.Equal(0f, fatigue.GetFatigue(player));
        Assert.Equal(0f, fatigue.GetWear(player));
    }

    [Fact]
    public void CumulativeWearLimitsRecoveryAndHalftimeProvidesPartialWearRelief()
    {
        var fatigue = new FatigueTracker();
        var contactPlayer = new PlayerId(10);
        var lightPlayer = new PlayerId(11);

        for (int i = 0; i < 600; i++)
        {
            fatigue.RecordLiveTick(contactPlayer, 0.14f, 8.4f, sprinting: true, contact: true);
            fatigue.RecordLiveTick(lightPlayer, 0.10f, 6.0f, sprinting: false, contact: false);
        }

        float contactWear = fatigue.GetWear(contactPlayer);
        float lightWear = fatigue.GetWear(lightPlayer);
        Assert.InRange(contactWear, 0.01f, FatigueTracker.MaximumCumulativeWear);
        Assert.True(contactWear > lightWear, "Sustained contact snaps must accumulate more wear than non-contact snaps.");
        Assert.True(fatigue.GetMaxStaminaCeiling(contactPlayer) < 1f);

        // Between-plays and timeout recoveries reduce acute fatigue, clamped at cumulative wear floor.
        for (int r = 0; r < 12; r++)
        {
            fatigue.RecoverBetweenPlays();
        }

        Assert.Equal(contactWear, fatigue.GetFatigue(contactPlayer), 5);
        Assert.Equal(1f - contactWear, fatigue.GetStamina(contactPlayer), 5);

        // Quarter break & halftime provide partial wear relief while keeping persistent game wear above zero.
        fatigue.RecoverQuarterBreak();
        float afterQuarterWear = fatigue.GetWear(contactPlayer);
        Assert.InRange(afterQuarterWear, 0.005f, contactWear - 0.0005f);

        fatigue.RecoverHalftime();
        float afterHalftimeWear = fatigue.GetWear(contactPlayer);
        Assert.InRange(afterHalftimeWear, 0.005f, afterQuarterWear - 0.0005f);
        Assert.Equal(afterHalftimeWear, fatigue.GetFatigue(contactPlayer), 5);
    }

    [Fact]
    public void DepthChartResolutionRecordsLegalSubstitutionReasonsForFatigueWearAndInjury()
    {
        TeamDefinition team = TeamTestSupport.LoadDefault().Get("ironworks-forge");
        PlayDefinition offense = PlaybookLoader.LoadOffenseFile(
            Path.Combine(TeamTestSupport.RepositoryRoot, "content", "base", "plays", "shotgun-slants.offense.json"));
        RosterPlayerDefinition[] qbs =
        [
            .. team.Roster
                .Where(player => player.PrimaryRole == PositionRole.Quarterback)
                .OrderBy(player => player.DepthOrder)
        ];
        RosterPlayerDefinition[] rbs =
        [
            .. team.Roster
                .Where(player => player.PrimaryRole == PositionRole.RunningBack)
                .OrderBy(player => player.DepthOrder)
        ];
        RosterPlayerDefinition[] wrs =
        [
            .. team.Roster
                .Where(player => player.PrimaryRole == PositionRole.Receiver)
                .OrderBy(player => player.DepthOrder)
        ];

        var fatigue = new FatigueTracker();
        // 1. Fatigue rotation on QB1
        fatigue.SetFatigue(qbs[0].PlayerId, 0.85f);
        // 2. Cumulative wear + fatigue rotation on RB1
        fatigue.SetWear(rbs[0].PlayerId, 0.22f);
        fatigue.SetFatigue(rbs[0].PlayerId, 0.80f);
        // 3. Injury unavailability on WR1
        fatigue.SetUnavailable(wrs[0].PlayerId, "Ankle sprain");

        DepthChartResolution resolved = DepthChartResolver.ResolveOffense(team, offense, fatigue);

        DepthChartSubstitution qbSub = Assert.Single(resolved.Substitutions, s => s.Starter.PlayerId == qbs[0].PlayerId);
        Assert.Equal(DepthChartSubstitutionReason.FatigueRotation, qbSub.Reason);
        Assert.Equal(qbs[1].PlayerId, qbSub.ActivePlayer.PlayerId);
        Assert.Contains(qbs[1].Name, qbSub.Summary, StringComparison.Ordinal);

        DepthChartSubstitution rbSub = Assert.Single(resolved.Substitutions, s => s.Starter.PlayerId == rbs[0].PlayerId);
        Assert.Equal(DepthChartSubstitutionReason.CumulativeWear, rbSub.Reason);
        Assert.Equal(rbs[1].PlayerId, rbSub.ActivePlayer.PlayerId);
        Assert.True(rbSub.StarterWear >= 0.22f);

        DepthChartSubstitution wrSub = Assert.Single(resolved.Substitutions, s => s.Starter.PlayerId == wrs[0].PlayerId);
        Assert.Equal(DepthChartSubstitutionReason.InjuryUnavailable, wrSub.Reason);
        Assert.Equal(wrs[1].PlayerId, wrSub.ActivePlayer.PlayerId);
        Assert.Contains("Ankle sprain", wrSub.Summary, StringComparison.Ordinal);
    }
}

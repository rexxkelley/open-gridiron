// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using Xunit;

namespace OpenGridiron.Tests.Content;

public sealed class ContentPackLoaderTests
{
    [Fact]
    public void BasePack_LoadsValidatedIdentityAndProjection()
    {
        ContentLoadResult result = ContentPackTestSupport.LoadBase();

        Assert.True(result.IsValid);
        Assert.Empty(result.Diagnostics);
        ResolvedContentPack pack = Assert.IsType<ResolvedContentPack>(result.Pack);
        Assert.Equal("og.base.m0", pack.PackId);
        Assert.Equal(1, pack.Revision);
        Assert.Equal(1, pack.SchemaVersion);
        Assert.Equal("m0-04-movement-v1", pack.RulesId);
        Assert.Matches("^[0-9a-f]{64}$", pack.ContentSha256);
        Assert.Equal(1, pack.Configuration.SchemaVersion);
        Assert.Equal(60, pack.Configuration.TickRateHz);
        Assert.Equal(FieldDimensions.Reference, pack.Configuration.Field);
        Assert.Equal(2, pack.Teams.Count);
        Assert.Equal(new ResolvedTeam(1, "og.base.iron", "Iron"), pack.Teams[0]);
        Assert.Equal(new ResolvedTeam(2, "og.base.timber", "Timber"), pack.Teams[1]);
        Assert.Equal(22, pack.Players.Count);
        Assert.Equal(11, pack.Players.Count(static player => player.Pose.TeamId == new TeamId(1)));
        Assert.Equal(11, pack.Players.Count(static player => player.Pose.TeamId == new TeamId(2)));
        Assert.All(pack.Players, static player =>
        {
            Assert.True(player.PhysicalProperties.MassKilograms > 0);
            Assert.True(player.PhysicalProperties.MaxSprintSpeedMetersPerSecond >=
                player.PhysicalProperties.MaxSpeedMetersPerSecond);
            Assert.InRange(player.Pose.HeadingRadians, -Math.PI, Math.PI);
            Assert.True(player.Pose.HeadingRadians < Math.PI);
            Assert.Equal(0f, player.Pose.PositionMeters.Z);
        });
    }

    [Fact]
    public void BasePack_ReloadResolvesIdenticalInputsAndDigest()
    {
        ResolvedContentPack first = ContentPackTestSupport.LoadBaseOrFail();
        ResolvedContentPack second = ContentPackTestSupport.LoadBaseOrFail();

        Assert.Equal(first.ContentSha256, second.ContentSha256);
        Assert.Equal(first.Configuration, second.Configuration);
        Assert.Equal(first.Teams, second.Teams);
        Assert.Equal(first.Players, second.Players);
        Assert.Equal(first.Players.Select(static player => player.Pose), second.Players.Select(static player => player.Pose));
    }

    [Fact]
    public void BasePack_IsRelocatableWithoutChangingDigest()
    {
        using TempPack relocated = ContentPackTestSupport.CopyOfBase();
        ContentLoadResult result = relocated.Load();

        Assert.True(result.IsValid);
        ResolvedContentPack pack = result.Pack!;
        ResolvedContentPack original = ContentPackTestSupport.LoadBaseOrFail();
        Assert.Equal(original.ContentSha256, pack.ContentSha256);
        Assert.Equal(original.Players, pack.Players);
    }

    [Fact]
    public void BasePack_OrdersPlayersByStableIdWithContiguousMatchIds()
    {
        ResolvedContentPack pack = ContentPackTestSupport.LoadBaseOrFail();
        string[] stableIds = pack.Players.Select(static player => player.StablePlayerId).ToArray();
        string[] sorted = stableIds.OrderBy(static id => id, StringComparer.Ordinal).ToArray();

        Assert.Equal(sorted, stableIds);
        Assert.Equal(stableIds.Length, stableIds.Distinct(StringComparer.Ordinal).Count());
        for (int i = 0; i < pack.Players.Count; i++)
        {
            ResolvedPlayer player = pack.Players[i];
            Assert.Equal(i + 1, player.Pose.PlayerId.Value);
            Assert.Equal(i + 1, player.Pose.EntityId.Value);
            Assert.True(player.Pose.TeamId.Value is 1 or 2);
        }
    }

    [Fact]
    public void BasePack_ExposesReadOnlyResolvedCollections()
    {
        ResolvedContentPack pack = ContentPackTestSupport.LoadBaseOrFail();
        var players = Assert.IsAssignableFrom<IList<ResolvedPlayer>>(pack.Players);
        var teams = Assert.IsAssignableFrom<IList<ResolvedTeam>>(pack.Teams);

        Assert.Throws<NotSupportedException>(() => players.Add(pack.Players[0]));
        Assert.Throws<NotSupportedException>(() => teams.Add(pack.Teams[0]));
    }
}

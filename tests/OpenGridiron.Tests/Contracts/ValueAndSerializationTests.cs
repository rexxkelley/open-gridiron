// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.Contracts;

public sealed class ValueAndSerializationTests
{
    private static readonly JsonSerializerOptions FixtureJson = new()
    {
        IncludeFields = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    [Fact]
    public void IdentityValues_RequirePositiveNumbersAndUseValueEquality()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MatchId(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EntityId(-2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerId(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TeamId(-7));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ControllerId(0));
        Assert.Equal(new PlayerId(3), new PlayerId(3));
        Assert.NotEqual(new PlayerId(3), new PlayerId(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationTick(-1));
        Assert.Equal(default, new SimulationTick(0));
    }

    [Fact]
    public void Configuration_ComputesTimeFromTickAndRejectsUnsupportedValues()
    {
        SimulationConfiguration reference = SimulationConfiguration.Default;
        Assert.Equal(60, reference.TickRateHz);
        Assert.Equal(1.0 / 60, reference.StepSeconds);
        Assert.Equal(1.5, reference.ElapsedSeconds(new SimulationTick(90)));
        var custom = new SimulationConfiguration(1, 120, FieldDimensions.Reference);
        Assert.Equal(1.5, custom.ElapsedSeconds(new SimulationTick(180)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationConfiguration(2, 60, FieldDimensions.Reference));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationConfiguration(1, 0, FieldDimensions.Reference));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationConfiguration(1, 241, FieldDimensions.Reference));
    }

    [Fact]
    public void PhysicalInputs_RejectInvalidLimitsAndRoundTrip()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerPhysicalProperties(0, 4, 7, 2, 3, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerPhysicalProperties(100, 5, 4, 2, 3, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerPhysicalProperties(100, 4, 7, float.NaN, 3, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerPhysicalProperties(100, 4, 7, 2, -3, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerPhysicalProperties(100, 4, 7, 2, 3, float.PositiveInfinity));
        var physical = new PlayerPhysicalProperties(100, 4, 7, 2, 3, 4);
        Assert.Equal(physical, RoundTrip(physical));
    }

    [Fact]
    public void CommittedStepFixture_RoundTripsTypedPayloadsAndNonzeroVectors()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Contracts", "Fixtures", "committed-tick-v1.json");
        StepResult step = JsonSerializer.Deserialize<StepResult>(File.ReadAllText(path), FixtureJson)!;
        Assert.Equal(new MatchId(1), step.Snapshot.MatchId);
        Assert.Equal(new SimulationTick(2), step.Snapshot.Tick);
        PlayerSnapshot player = Assert.Single(step.Snapshot.Players);
        Assert.Equal(new EntityId(14), player.EntityId);
        Assert.Equal(new Vector3(3, 4, 0), player.PositionMeters);
        Assert.Equal(Vector3.UnitX, player.VelocityMetersPerSecond);
        SimulationEvent movement = Assert.Single(step.Events);
        Assert.Equal(SimulationEventKind.MovementIntentApplied, movement.Kind);
        CommandEnvelope command = Assert.Single(step.AppliedCommands);
        Assert.Equal(new MoveIntent(0.75f, -0.25f, true), command.Intent);
        Assert.Equal(player.PlayerId, command.PlayerId);
        Assert.Equal(player.PlayerId, movement.PlayerId);

        StepResult restored = RoundTrip(step);
        Assert.Equal(step.Snapshot.MatchId, restored.Snapshot.MatchId);
        Assert.Equal(step.Snapshot.Tick, restored.Snapshot.Tick);
        Assert.Equal(step.Snapshot.Players, restored.Snapshot.Players);
        Assert.Equal(step.Events, restored.Events);
        Assert.Equal(step.AppliedCommands, restored.AppliedCommands);
    }

    [Fact]
    public void JsonFixtureDecoder_RejectsMissingInputMembersAndInvalidIdentifiers()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CommandEnvelope>("{}", FixtureJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MoveIntent>("""{"Longitudinal":0,"Sprint":true}""", FixtureJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MoveIntent>("""{"Longitudinal":"NaN","Lateral":0,"Sprint":false}""", FixtureJson));
        Assert.Throws<ArgumentOutOfRangeException>(() => JsonSerializer.Deserialize<PlayerId>("""{"Value":0}""", FixtureJson));
    }

    [Fact]
    public void ReplayMetadata_PinsConfigurationAndFullWidthSeeds()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        static ReplayMetadata Create(int version, string contentHash) => new(
            version, new(9), SimulationConfiguration.Default, contentHash, "practice@1", "reference@1",
            "example-build", "win-x64/net10", "example-prng@1", new(42, ulong.MaxValue, 0));

        ReplayMetadata metadata = Create(ContractVersion.Current, hash);
        Assert.Equal(metadata, RoundTrip(metadata));
        Assert.Throws<ArgumentException>(() => Create(1, hash.ToUpperInvariant()));
        Assert.Throws<ArgumentException>(() => Create(1, hash[..63]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(2, hash));
    }

    private static T RoundTrip<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, FixtureJson), FixtureJson)!;
}

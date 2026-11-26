// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Contract defaults, backend identity and invalid-number/configuration admission.</summary>
public sealed class LocomotionValidationTests
{
    [Fact]
    public void BackendIdentity_IsM1LocomotionOverTheExistingRulesAndRandomAlgorithm()
    {
        Assert.Equal("m1-locomotion-v1", MatchRunner.LocomotionBackendId);
        Assert.Equal("m0-04-movement-v1", MatchRunner.RulesId);
        Assert.Equal("splitmix64-v1", MatchRunner.RandomAlgorithmId);
    }

    [Fact]
    public void BackendSelection_UsesPhysicalAccelerationForM1AndKeepsM0AtUnitScale()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical(acceleration: 6f);
        using MatchRunner legacy = new(
            LocomotionScenario.Metadata(
                configuration: LocomotionScenario.Configuration(0f), backendId: MatchRunner.BackendId),
            [LocomotionScenario.Player(1, physical)]);
        using MatchRunner locomotion = LocomotionScenario.Runner(physical);

        PlayerSnapshot legacyFirst = LocomotionScenario.Commit(legacy, 1f, 0f);
        PlayerSnapshot locomotionFirst = LocomotionScenario.Commit(locomotion, 1f, 0f);

        LocomotionScenario.AssertClose(1, LocomotionScenario.Speed(legacyFirst), 1e-5);
        Assert.True(LocomotionScenario.Speed(locomotionFirst) <=
            physical.AccelerationMetersPerSecondSquared * LocomotionScenario.StepSeconds + 1e-4f);

        PlayerSnapshot later = LocomotionScenario.Run(locomotion, 240, 1f, 0f);
        Assert.True(LocomotionScenario.Speed(later) > 3f,
            "M1 locomotion should accelerate past the synthetic M0 unit scale.");
    }

    [Fact]
    public void Configuration_LegacyConstructorDefaultsRunoffToZeroAndExplicitValueRoundTrips()
    {
        var legacy = new SimulationConfiguration(
            SimulationConfiguration.CurrentSchemaVersion,
            LocomotionScenario.TickRateHz,
            FieldDimensions.Reference);
        LocomotionScenario.AssertClose(0, legacy.PracticeRunoffMeters, 1e-9);

        SimulationConfiguration configured = LocomotionScenario.Configuration(5f);
        LocomotionScenario.AssertClose(5, configured.PracticeRunoffMeters, 1e-6);
        Assert.Equal(FieldDimensions.Reference, configured.Field);
    }

    [Fact]
    public void Configuration_LegacyDefaultsMatchTheRecordedSetup()
    {
        LocomotionScenario.AssertClose(0, SimulationConfiguration.Default.PracticeRunoffMeters, 1e-9);
        LocomotionScenario.AssertClose(5, SimulationConfiguration.DefaultPracticeRunoffMeters, 1e-6);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(20.1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Configuration_RejectsInvalidRunoff(float runoff)
    {
        Assert.ThrowsAny<ArgumentException>(() => new SimulationConfiguration(
            SimulationConfiguration.CurrentSchemaVersion,
            LocomotionScenario.TickRateHz,
            FieldDimensions.Reference,
            runoff));
    }

    [Fact]
    public void MoveIntent_KeepFacingIsOptionalAndDefaultsFalse()
    {
        Assert.False(new MoveIntent(1f, 0f, false).KeepFacing);
        Assert.True(new MoveIntent(1f, 0f, false, true).KeepFacing);
        Assert.True(new MoveIntent(0f, 1f, true, true).KeepFacing);
        Assert.True(new MoveIntent(0f, 1f, true, true).Sprint);
    }

    [Fact]
    public void PlayerPhysicalProperties_LegacyConstructorGetsUsableHeightAndTraction()
    {
        var legacy = new PlayerPhysicalProperties(90f, 5f, 8f, 4f, 5f, 6f);

        Assert.True(float.IsFinite(legacy.HeightMeters));
        Assert.InRange(legacy.HeightMeters, 1.5f, 2.2f);
        Assert.True(float.IsFinite(legacy.GroundTraction));
        Assert.True(legacy.GroundTraction > 0);
    }

    [Fact]
    public void PlayerPhysicalProperties_RoundTripsHeightAndTraction()
    {
        var athlete = new PlayerPhysicalProperties(102f, 4.8f, 7.2f, 5.1f, 6.3f, 4.4f, 1.93f, 0.82f);

        Assert.Equal(1.93f, athlete.HeightMeters);
        Assert.Equal(0.82f, athlete.GroundTraction);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(-0.1f, 1f)]
    [InlineData(float.NaN, 1f)]
    [InlineData(float.PositiveInfinity, 1f)]
    [InlineData(1.85f, -0.1f)]
    [InlineData(1.85f, float.NaN)]
    [InlineData(1.85f, float.NegativeInfinity)]
    public void PlayerPhysicalProperties_RejectsInvalidHeightAndTraction(float height, float traction)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            new PlayerPhysicalProperties(90f, 5f, 8f, 4f, 5f, 6f, height, traction));
    }

    [Theory]
    [InlineData(float.NaN, 0f)]
    [InlineData(float.PositiveInfinity, 0f)]
    [InlineData(0f, float.NaN)]
    [InlineData(0f, float.NegativeInfinity)]
    public void CommandAdmission_RejectsNonfiniteM1Intents(float longitudinal, float lateral)
    {
        using MatchRunner runner = LocomotionScenario.Runner();
        long tick = runner.Snapshot.Tick.Value + 1;
        CommandEnvelope command = LocomotionScenario.Command(tick, longitudinal, lateral);

        CommandReceipt receipt = runner.Submit(new ControllerId(1), command);

        Assert.False(receipt.IsScheduled);
        Assert.Equal(CommandRejection.NonfiniteIntent, receipt.Rejection);
        Assert.Equal(0L, runner.Snapshot.Tick.Value);
    }

    [Fact]
    public void LegacyBackend_RejectsFacingLockAndKeepsTheThreeArgumentIntentPath()
    {
        using MatchRunner legacy = new(
            LocomotionScenario.Metadata(
                configuration: LocomotionScenario.Configuration(0f), backendId: MatchRunner.BackendId),
            [LocomotionScenario.Player(1, LocomotionScenario.Physical())]);

        long tick = legacy.Snapshot.Tick.Value + 1;
        CommandReceipt locked = legacy.Submit(
            new ControllerId(1),
            new CommandEnvelope(
                ContractVersion.Current,
                LocomotionScenario.Match,
                new ControllerId(1),
                1,
                new SimulationTick(tick),
                new PlayerId(1),
                new MoveIntent(1f, 0f, false, true)));
        Assert.False(locked.IsScheduled);
        Assert.Equal(CommandRejection.DisallowedPhase, locked.Rejection);

        CommandReceipt legacyIntent = legacy.Submit(
            new ControllerId(1), LocomotionScenario.Command(tick, 1f, 0f));
        Assert.True(legacyIntent.IsScheduled);
        LocomotionScenario.AssertClose(
            1, LocomotionScenario.Speed(LocomotionScenario.CommitIdle(legacy)), 1e-5);
    }

    [Fact]
    public void CommandAdmission_PreservesKeepFacingAndClampsOversizedAxes()
    {
        using MatchRunner runner = LocomotionScenario.Runner();
        long tick = runner.Snapshot.Tick.Value + 1;
        var command = new CommandEnvelope(
            ContractVersion.Current,
            LocomotionScenario.Match,
            new ControllerId(1),
            1,
            new SimulationTick(tick),
            new PlayerId(1),
            new MoveIntent(7f, -9f, true, true));

        CommandReceipt receipt = runner.Submit(new ControllerId(1), command);
        Assert.True(receipt.IsScheduled);

        StepResult result = runner.AdvanceOneTick();
        CommandEnvelope applied = Assert.Single(result.AppliedCommands);
        Assert.True(applied.Intent.KeepFacing);
        Assert.True(applied.Intent.Sprint);
        Assert.InRange(applied.Intent.Longitudinal, -1f, 1f);
        Assert.InRange(applied.Intent.Lateral, -1f, 1f);
    }
}

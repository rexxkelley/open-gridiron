// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Cli;

internal sealed record CliResult
{
    public required string Format { get; init; }
    public required int FormatVersion { get; init; }
    public required string Command { get; init; }
    public required bool Ok { get; init; }
    public string? Scenario { get; init; }
    public string? Recording { get; init; }
    public bool? CompatibleWithCurrent { get; init; }
    public string? Incompatibility { get; init; }
    public required int PlayerCount { get; init; }
    public required int Ticks { get; init; }
    public required long FinalTick { get; init; }
    public required string TickZeroHash { get; init; }
    public required string FinalHash { get; init; }
    public required int AppliedCommandCount { get; init; }
    public required int EventCount { get; init; }
    public int TicksVerified { get; init; }
    public string? ExpectedHash { get; init; }
    public bool? Verified { get; init; }
    public string? Failure { get; init; }
    public required RecordingMetadata Metadata { get; init; }
    public required RecordedSnapshot FinalSnapshot { get; init; }
}

internal sealed record BenchmarkResult
{
    public required string Format { get; init; }
    public required int FormatVersion { get; init; }
    public required string Command { get; init; }
    public required bool Ok { get; init; }
    public required int PlayerCount { get; init; }
    public required int Ticks { get; init; }
    public required int WarmupTicks { get; init; }
    public required RecordingSeeds Seeds { get; init; }
    public required double WallMilliseconds { get; init; }
    public required double TicksPerSecond { get; init; }
    public required double P50Microseconds { get; init; }
    public required double P95Microseconds { get; init; }
    public required double P99Microseconds { get; init; }
    public required long AllocatedBytes { get; init; }
    public required double BytesPerTick { get; init; }
    public required long FinalTick { get; init; }
    public required string FinalHash { get; init; }
}

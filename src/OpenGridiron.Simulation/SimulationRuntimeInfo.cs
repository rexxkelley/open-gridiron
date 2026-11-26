// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation;

/// <summary>
/// Minimal M0-01 bootstrap probe confirming engine-independent Simulation -> Contracts wiring.
/// Authoritative tick kernel and football mechanics are intentionally deferred to M0-04+.
/// </summary>
public static class SimulationRuntimeInfo
{
    public static string GetStatusSummary() =>
        $"{BootstrapMetadata.ProductName} Simulation {BootstrapMetadata.BaselineVersion} ({BootstrapMetadata.CoreLicense})";
}

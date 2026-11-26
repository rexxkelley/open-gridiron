// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Contracts;

/// <summary>
/// Minimal M0-01 bootstrap identity metadata for the engine-independent contracts assembly.
/// Gameplay contracts are intentionally deferred to M0-02/M0-03.
/// </summary>
public static class BootstrapMetadata
{
    public const string ProductName = "OpenGridiron";
    public const string BaselineVersion = "0.0.1-m0.1";
    public const string CoreLicense = "Apache-2.0";
}

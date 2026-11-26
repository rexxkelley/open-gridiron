// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.InteropServices;
using OpenGridiron.Contracts;

namespace OpenGridiron.Cli;

/// <summary>
/// Build and environment identities recorded with a replay. Exact replay is
/// promised only when both sides report the same identities.
/// </summary>
public static class CliIdentity
{
    public static string DefaultBuildId { get; } = CreateBuildId();

    public static string DefaultEnvironmentId { get; } =
        $"dotnet-{Environment.Version}-{RuntimeInformation.RuntimeIdentifier}";

    private static string CreateBuildId()
    {
        Assembly assembly = typeof(CliApplication).Assembly;
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";
        return $"{BootstrapMetadata.ProductName.ToLowerInvariant()}-cli/{version}-m0-05";
    }
}

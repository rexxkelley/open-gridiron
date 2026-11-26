// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Cli;

/// <summary>Stable process exit codes for headless callers and scripts.</summary>
public static class CliExitCodes
{
    public const int Success = 0;
    public const int VerificationFailed = 1;
    public const int UsageError = 2;
    public const int MalformedInput = 3;
    public const int Incompatible = 4;
    public const int InternalError = 5;
}

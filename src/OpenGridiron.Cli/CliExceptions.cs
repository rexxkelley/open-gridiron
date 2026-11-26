// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Cli;

/// <summary>Invalid command line or semantically invalid scenario data.</summary>
internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>Unreadable, truncated, oversized or structurally corrupt input.</summary>
internal sealed class CliMalformedInputException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>A well-formed input that this build or environment cannot execute exactly.</summary>
internal sealed class CliIncompatibleException(string message) : Exception(message);

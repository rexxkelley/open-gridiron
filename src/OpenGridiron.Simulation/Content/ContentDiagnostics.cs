// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace OpenGridiron.Simulation.Content;

/// <summary>Stable diagnostic codes emitted by the gameplay content loader.</summary>
public static class ContentDiagnosticCodes
{
    public const string PackPathInvalid = "content.pack-path-invalid";
    public const string PackNotFound = "content.pack-not-found";
    public const string ManifestMissing = "content.manifest-missing";
    public const string ManifestTooLarge = "content.manifest-too-large";
    public const string ManifestUnreadable = "content.manifest-unreadable";
    public const string ResourceTooLarge = "content.resource-too-large";
    public const string ResourceUnreadable = "content.resource-unreadable";
    public const string ResourceMissing = "content.resource-missing";
    public const string ResourceHashMismatch = "content.resource-hash-mismatch";
    public const string DuplicateResource = "content.duplicate-resource";
    public const string MalformedJson = "content.malformed-json";
    public const string UnsupportedSchema = "content.unsupported-schema";
    public const string InvalidValue = "content.invalid-value";
    public const string InvalidStableId = "content.invalid-stable-id";
    public const string DuplicateId = "content.duplicate-id";
    public const string UnresolvedReference = "content.unresolved-reference";
    public const string UnitMismatch = "content.unit-mismatch";
    public const string UnsafePath = "content.unsafe-path";
    public const string NonFinite = "content.nonfinite";
    public const string OutOfBounds = "content.out-of-bounds";
}

/// <summary>A single deterministic problem found while validating content.</summary>
public sealed record ContentDiagnostic
{
    public ContentDiagnostic(string code, string location, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(location);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Code = code;
        Location = location;
        Message = message;
    }

    /// <summary>Stable code from <see cref="ContentDiagnosticCodes"/>.</summary>
    public string Code { get; }

    /// <summary>Document-relative location such as <c>manifest.teams[0].teamId</c>.</summary>
    public string Location { get; }

    public string Message { get; }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Code} at {Location}: {Message}");
}

/// <summary>
/// Outcome of loading a pack. A rejected pack never exposes a partially resolved projection.
/// </summary>
public sealed class ContentLoadResult
{
    private static readonly IReadOnlyList<ContentDiagnostic> NoDiagnostics = Array.AsReadOnly(Array.Empty<ContentDiagnostic>());

    internal ContentLoadResult(ResolvedContentPack? pack, IReadOnlyList<ContentDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Pack = pack;
        Diagnostics = diagnostics;
    }

    public ResolvedContentPack? Pack { get; }

    public IReadOnlyList<ContentDiagnostic> Diagnostics { get; }

    public bool IsValid => Pack is not null;

    internal static ContentLoadResult Success(ResolvedContentPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        return new ContentLoadResult(pack, NoDiagnostics);
    }

    internal static ContentLoadResult Failure(IReadOnlyList<ContentDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        return new ContentLoadResult(null, diagnostics);
    }
}

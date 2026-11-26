// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Simulation.Content;

/// <summary>Validation for content-resource paths and stable authored IDs.</summary>
internal static class ContentPathPolicy
{
    internal const int MaximumPathLength = 128;
    internal const int MaximumSegmentLength = 64;
    internal const int MinimumStableIdLength = 3;
    internal const int MaximumStableIdLength = 64;

    private static readonly char[] PathSeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    /// <summary>Returns a reason when the relative path is unsafe, or null when it is normalized and relative.</summary>
    internal static string? ValidateRelativePath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "Resource paths must not be empty.";
        }

        if (path.Length > MaximumPathLength)
        {
            return "Resource paths are limited to 128 characters.";
        }

        if (path[0] == '/' || path.Contains('\\'))
        {
            return "Resource paths must use forward slashes and be relative to the pack directory.";
        }

        if (path.Contains(':'))
        {
            return "Resource paths must not contain a drive or scheme separator.";
        }

        if (!path.EndsWith(".json", StringComparison.Ordinal))
        {
            return "Resource paths must name a lowercase .json file.";
        }

        ReadOnlySpan<char> remaining = path;
        while (!remaining.IsEmpty)
        {
            int separator = remaining.IndexOf('/');
            ReadOnlySpan<char> segment = separator < 0 ? remaining : remaining[..separator];
            if (segment.IsEmpty || segment.SequenceEqual(".") || segment.SequenceEqual(".."))
            {
                return "Resource paths must not contain empty, current or parent segments.";
            }

            if (segment.Length > MaximumSegmentLength)
            {
                return "Resource path segments are limited to 64 characters.";
            }

            foreach (char character in segment)
            {
                bool allowed = char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-';
                if (!allowed)
                {
                    return "Resource path segments may contain only ASCII letters, digits, '.', '_' and '-'.";
                }
            }

            remaining = separator < 0 ? ReadOnlySpan<char>.Empty : remaining[(separator + 1)..];
        }

        return null;
    }

    /// <summary>Returns whether the resolved path is inside the pack directory.</summary>
    internal static bool IsWithinRoot(string rootDirectory, string fullPath)
    {
        string rootWithSeparator = rootDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? rootDirectory
            : rootDirectory + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(rootWithSeparator, comparison);
    }

    /// <summary>Rejects a resource whose path, including any parent below the root, contains a link.</summary>
    internal static bool ContainsLink(string rootDirectory, string fullPath)
    {
        string relative = Path.GetRelativePath(rootDirectory, fullPath);
        string current = rootDirectory;
        foreach (string segment in relative.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Stable authored IDs use lowercase ASCII; content IDs additionally require a namespace separator.</summary>
    internal static string? ValidateStableId(string value, string label, bool requireNamespaceSeparator = true)
    {
        if (string.IsNullOrEmpty(value))
        {
            return $"{label} must not be empty.";
        }

        if (value.Length is < MinimumStableIdLength or > MaximumStableIdLength)
        {
            return $"{label} must contain between 3 and 64 characters.";
        }

        char first = value[0];
        if (!char.IsAsciiLetterLower(first) && !char.IsAsciiDigit(first))
        {
            return $"{label} must start with a lowercase ASCII letter or digit.";
        }

        if (requireNamespaceSeparator && !value.Contains('.'))
        {
            return $"{label} must contain a namespace separator ('.').";
        }

        if (value.Contains("..", StringComparison.Ordinal))
        {
            return $"{label} must not contain consecutive '.' characters.";
        }

        foreach (char character in value)
        {
            bool allowed = char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character)
                || character is '.' or '_' or '-';
            if (!allowed)
            {
                return $"{label} may contain only lowercase ASCII letters, digits, '.', '_' and '-'.";
            }
        }

        return null;
    }
}

// SPDX-License-Identifier: Apache-2.0

namespace OpenGridiron.Cli;

internal static class BoundedFile
{
    internal static byte[] Read(string path, int maximumBytes, string kind)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new CliUsageException($"A {kind} path is required.");
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new CliMalformedInputException($"The {kind} file '{path}' does not exist.");
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = stream.Length;
            if (length > maximumBytes)
            {
                throw new CliMalformedInputException(
                    $"The {kind} file '{path}' exceeds the {maximumBytes}-byte limit.");
            }

            byte[] bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
            {
                throw new CliMalformedInputException($"The {kind} file '{path}' changed size during the read.");
            }

            return bytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            NotSupportedException or ArgumentException or PathTooLongException)
        {
            throw new CliMalformedInputException($"Could not read the {kind} file '{path}': {exception.Message}", exception);
        }
    }

    internal static void WriteAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new CliUsageException("An output path is required.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliUsageException($"Invalid output path '{path}': {exception.Message}");
        }

        string? directory = Path.GetDirectoryName(fullPath);
        if (directory is null || !Directory.Exists(directory))
        {
            throw new CliUsageException($"Output directory for '{path}' does not exist.");
        }

        string temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, fullPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new CliMalformedInputException($"Could not write '{path}': {exception.Message}", exception);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (IOException)
            {
                // The original write or move failure is the diagnostic worth reporting.
            }
        }
    }
}

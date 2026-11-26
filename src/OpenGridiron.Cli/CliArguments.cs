// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace OpenGridiron.Cli;

/// <summary>Strict option parser for the small M0 command surface.</summary>
internal sealed class CliArguments
{
    private readonly Dictionary<string, string?> _options = new(StringComparer.Ordinal);
    private readonly List<string> _positionals = [];

    private CliArguments()
    {
    }

    internal IReadOnlyList<string> Positionals => _positionals;

    internal static CliArguments Parse(
        IReadOnlyList<string> args,
        IReadOnlySet<string> valueOptions,
        IReadOnlySet<string> flagOptions)
    {
        var parsed = new CliArguments();
        for (int i = 0; i < args.Count; i++)
        {
            string token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                parsed._positionals.Add(token);
                continue;
            }

            string name;
            string? inlineValue = null;
            int equals = token.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                name = token[..equals];
                inlineValue = token[(equals + 1)..];
                if (inlineValue.Length == 0)
                {
                    throw new CliUsageException($"Option '{name}' requires a value.");
                }
            }
            else
            {
                name = token;
            }

            if (flagOptions.Contains(name))
            {
                if (inlineValue is not null)
                {
                    throw new CliUsageException($"Option '{name}' does not take a value.");
                }

                if (!parsed._options.TryAdd(name, null))
                {
                    throw new CliUsageException($"Option '{name}' was specified more than once.");
                }

                continue;
            }

            if (!valueOptions.Contains(name))
            {
                throw new CliUsageException($"Unknown option '{name}'.");
            }

            if (inlineValue is null)
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new CliUsageException($"Option '{name}' requires a value.");
                }

                inlineValue = args[++i];
            }

            if (!parsed._options.TryAdd(name, inlineValue))
            {
                throw new CliUsageException($"Option '{name}' was specified more than once.");
            }
        }

        return parsed;
    }

    internal bool Has(string name) => _options.ContainsKey(name);

    internal string Require(string name)
    {
        if (!_options.TryGetValue(name, out string? value) || value is null)
        {
            throw new CliUsageException($"Missing required option '{name}'.");
        }

        return value;
    }

    internal string? Optional(string name) =>
        _options.TryGetValue(name, out string? value) ? value : null;

    internal int Int(string name, int defaultValue, int minimum, int maximum)
    {
        string? raw = Optional(name);
        if (raw is null)
        {
            return defaultValue;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
            value < minimum || value > maximum)
        {
            throw new CliUsageException($"Option '{name}' must be an integer from {minimum} to {maximum}.");
        }

        return value;
    }

    internal long Long(string name, long defaultValue, long minimum, long maximum)
    {
        string? raw = Optional(name);
        if (raw is null)
        {
            return defaultValue;
        }

        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ||
            value < minimum || value > maximum)
        {
            throw new CliUsageException($"Option '{name}' must be an integer from {minimum} to {maximum}.");
        }

        return value;
    }

    internal ulong ULong(string name, ulong defaultValue)
    {
        string? raw = Optional(name);
        if (raw is null)
        {
            return defaultValue;
        }

        if (!ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
        {
            throw new CliUsageException($"Option '{name}' must be an unsigned 64-bit integer.");
        }

        return value;
    }

    internal string SinglePositional(string command)
    {
        if (_positionals.Count != 1)
        {
            throw new CliUsageException($"Command '{command}' requires exactly one file argument.");
        }

        return _positionals[0];
    }
}

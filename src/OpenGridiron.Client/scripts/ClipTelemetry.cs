// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>
/// Development count of every clip the runtime starts, so an animation nothing can reach shows up as a zero. Off (and
/// free) unless a lab or a check switches it on.
/// </summary>
internal static class ClipTelemetry
{
    private static Dictionary<string, int>? _starts;

    public static IReadOnlyDictionary<string, int> Starts => _starts ?? [];

    public static void Enable() => _starts = new Dictionary<string, int>(StringComparer.Ordinal);

    public static void Disable() => _starts = null;

    public static void Started(string clip)
    {
        if (_starts is { } starts)
        {
            starts[clip] = starts.GetValueOrDefault(clip) + 1;
        }
    }
}

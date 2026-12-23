// SPDX-License-Identifier: GPL-3.0-only

using System.Reflection;
using System.Text.Json;

namespace OpenGridiron.Client;

/// <summary>
/// The named moments of the contact library's clips, in seconds: when a ball leaves a hand, a foot meets it, two men
/// touch. The Blender bake writes them beside the asset (<c>player-contact.markers.json</c>), so a retimed clip never
/// needs a number changed here.
/// </summary>
internal static class ClipMarkers
{
    private static readonly Dictionary<string, Dictionary<string, float>> Clips = Load();

    public static bool Knows(string? clip) => clip is not null && Clips.ContainsKey(clip);

    public static float? Find(string? clip, string marker) =>
        clip is not null && Clips.TryGetValue(clip, out Dictionary<string, float>? markers) &&
        markers.TryGetValue(marker, out float seconds) ? seconds : null;

    /// <summary>The marker's time, or <paramref name="fallback"/> for a clip that lacks it.</summary>
    public static float Seconds(string? clip, string marker, float fallback = 0f) => Find(clip, marker) ?? fallback;

    private static Dictionary<string, Dictionary<string, float>> Load()
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("player-contact.markers.json");
        return stream is null ? [] : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, float>>>(stream) ?? [];
    }
}

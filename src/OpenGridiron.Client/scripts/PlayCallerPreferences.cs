// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>
/// Session-scoped caller preferences. The play caller UI is rebuilt when the exhibition controller or menu is
/// recreated, so favorites cannot live only on one UI instance. The store is presentation-only: it never changes
/// simulation state, and it is shared by every caller in this process so a favorite survives side switches,
/// pause/settings visits, a rematch and returning to the menu.
/// </summary>
public sealed class PlayCallerPreferences
{
    private readonly HashSet<string> _offenseFavorites = new(StringComparer.Ordinal);
    private readonly HashSet<string> _defenseFavorites = new(StringComparer.Ordinal);

    /// <summary>The process-wide store used by production callers.</summary>
    public static PlayCallerPreferences Shared { get; } = new();

    public IReadOnlyCollection<string> OffenseFavorites => _offenseFavorites;
    public IReadOnlyCollection<string> DefenseFavorites => _defenseFavorites;

    public bool IsFavorite(bool isOffense, string playId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playId);
        return (isOffense ? _offenseFavorites : _defenseFavorites).Contains(playId);
    }

    public bool ToggleFavorite(bool isOffense, string playId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playId);
        HashSet<string> favorites = isOffense ? _offenseFavorites : _defenseFavorites;
        if (favorites.Remove(playId))
        {
            return false;
        }

        favorites.Add(playId);
        return true;
    }

    /// <summary>Clears both sides. Test/check entry points use this so session state cannot leak between scenarios.</summary>
    public void Reset()
    {
        _offenseFavorites.Clear();
        _defenseFavorites.Clear();
    }
}

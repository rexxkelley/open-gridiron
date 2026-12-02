// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>Text of one play-call card. A null line is not shown.</summary>
internal sealed record CallCardText(string Header, string OffenseCall, string OffenseDetail, string? DefenseCall, string Insight);

/// <summary>
/// GF-14: a short lower-third naming the called plays while the offense breaks the huddle and sets. It is shown
/// inside the existing pre-snap window and hidden at the snap, so it never holds the game or the play clock.
/// An opponent's call is shown only when no human plays against it.
/// </summary>
internal sealed partial class ExhibitionCallCard : CanvasLayer
{
    public const float ShowSeconds = 1.8f;
    private const float SlideSeconds = 0.18f;
    private const float FadeSeconds = 0.25f;

    private readonly ExhibitionMatch _match;
    private readonly ExhibitionStatsRecorder _stats;
    private readonly TeamDefinition _home;
    private readonly TeamDefinition _away;
    private readonly Func<TeamSide, bool> _isHuman;
    private readonly PanelContainer _panel;
    private readonly StyleBoxFlat _style;
    private readonly Label _header;
    private readonly Label _offense;
    private readonly Label _detail;
    private readonly Label _defense;
    private readonly Label _insight;
    private (int Match, int Play, string? Offense, string? Defense) _shownFor = (-1, -1, null, null);
    private float _elapsed;

    public ExhibitionCallCard(ExhibitionMatch match, ExhibitionStatsRecorder stats, TeamDefinition home,
        TeamDefinition away, Func<TeamSide, bool> isHuman)
    {
        _match = match;
        _stats = stats;
        _home = home;
        _away = away;
        _isHuman = isHuman;
        Name = "PlayCallCard";
        Layer = 16;
        _style = UiTheme.SidePanel(UiTheme.Offense, accentWidth: 5);
        _style.ContentMarginLeft = 14;
        _style.ContentMarginRight = 18;
        _style.ContentMarginTop = 8;
        _style.ContentMarginBottom = 9;
        // Bottom-left, stacked above the player card so it never meets the pre-snap bar on the right.
        _panel = new PanelContainer
        {
            Name = "PlayCallCardPanel",
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 16,
            OffsetRight = 436,
            OffsetBottom = -132,
            GrowVertical = Control.GrowDirection.Begin,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _panel.AddThemeStyleboxOverride("panel", _style);
        AddChild(_panel);
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 1);
        _panel.AddChild(rows);
        _header = AddRow(rows, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
        _offense = AddRow(rows, UiTheme.Display, 24, UiTheme.TextPrimary, uppercase: true);
        _detail = AddRow(rows, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
        _defense = AddRow(rows, UiTheme.Heading, 14, UiTheme.Defense, uppercase: true);
        _insight = AddRow(rows, UiTheme.Body, 12, UiTheme.Gold);
    }

    internal bool IsShowingForCheck => _panel.Visible;
    internal CallCardText? TextForCheck { get; private set; }
    internal int ShownCountForCheck { get; private set; }

    /// <summary>Shows the card once per set of calls on entering pre-snap and hides it at the snap or after its time.</summary>
    public void Advance(ExhibitionSnapshot snap, double delta)
    {
        if (snap.Phase != ExhibitionPhase.PreSnap)
        {
            _panel.Visible = false;
            return;
        }

        // New calls on the same down (after a timeout or an audible) get their own card.
        (int, int, string?, string?) key = (snap.MatchId.Value, snap.PlayNumber, snap.SelectedOffensePlayId, snap.SelectedDefensePlayId);
        if (key != _shownFor)
        {
            _shownFor = key;
            _elapsed = 0;
            TextForCheck = Compose(snap);
            if (TextForCheck is null)
            {
                _panel.Visible = false;
                return;
            }

            Fill(TextForCheck, snap.Possession == TeamSide.Home ? _home : _away);
            ShownCountForCheck++;
            _panel.Visible = true;
        }

        if (!_panel.Visible)
        {
            return;
        }

        _elapsed += (float)delta;
        float alpha = Math.Clamp(Math.Min(_elapsed / SlideSeconds, (ShowSeconds - _elapsed) / FadeSeconds), 0f, 1f);
        _panel.Modulate = new Color(1, 1, 1, alpha);
        _panel.OffsetLeft = 16 - 36 * (1 - Math.Clamp(_elapsed / SlideSeconds, 0f, 1f));
        _panel.OffsetRight = _panel.OffsetLeft + 420;
        _panel.Visible = _elapsed < ShowSeconds;
    }

    private CallCardText? Compose(ExhibitionSnapshot snap)
    {
        if (snap.DownDistance.IsKickoff || _match.PlannedAiKickKind is not null)
        {
            return null;
        }

        TeamSide offense = snap.Possession;
        TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        PlayCallUsage? Usage(TeamSide team, bool isOffense, string? id) =>
            _stats.GetPlayCallUsage(team, isOffense).FirstOrDefault(u => string.Equals(u.PlayId, id, StringComparison.Ordinal));
        return Compose(snap, _match.OffensePlaybook, _match.DefensePlaybook,
            offense == TeamSide.Home ? _home : _away, defense == TeamSide.Home ? _home : _away,
            revealOffense: !_isHuman(defense), revealDefense: !_isHuman(offense),
            Usage(offense, true, snap.SelectedOffensePlayId), Usage(defense, false, snap.SelectedDefensePlayId));
    }

    /// <summary>
    /// Pure card text. A side's call is revealed only when its opponent is AI; the insight comes from the revealed
    /// side's committed usage this game (the offense first).
    /// </summary>
    internal static CallCardText? Compose(ExhibitionSnapshot snap,
        IReadOnlyDictionary<string, PlayDefinition> offenseBook, IReadOnlyDictionary<string, PlayDefinition> defenseBook,
        TeamDefinition offense, TeamDefinition defense, bool revealOffense, bool revealDefense,
        PlayCallUsage? offenseUsage, PlayCallUsage? defenseUsage)
    {
        if (snap.SelectedOffensePlayId is not { } offenseId || !offenseBook.TryGetValue(offenseId, out PlayDefinition? offensePlay) ||
            snap.SelectedDefensePlayId is not { } defenseId || !defenseBook.TryGetValue(defenseId, out PlayDefinition? defensePlay) ||
            !revealOffense && !revealDefense)
        {
            return null;
        }

        PlayMetadata o = PlayCallerCatalog.Classify(offensePlay, isOffense: true);
        PlayMetadata d = PlayCallerCatalog.Classify(defensePlay, isOffense: false);
        string header = $"{offense.Abbreviation} OFFENSE · {Situation(snap.DownDistance)}";
        string defenseLine = revealDefense
            ? $"VS {defense.Abbreviation} {d.DisplayName} · {d.ConceptBadge}"
            : $"VS {defense.Abbreviation} DEFENSE";
        return revealOffense
            ? new CallCardText(header, o.DisplayName, $"{o.FormationLabel} · {o.ConceptBadge}", defenseLine,
                Insight(offenseUsage, isOffense: true))
            : new CallCardText($"{defense.Abbreviation} DEFENSE · {Situation(snap.DownDistance)}", d.DisplayName,
                d.ConceptBadge, $"VS {offense.Abbreviation} OFFENSE", Insight(defenseUsage, isOffense: false));
    }

    private static string Insight(PlayCallUsage? usage, bool isOffense) => usage is null || usage.Calls == 0
        ? "First call of the game"
        : PlayCallerInsights.FormatCallUsage(usage, isOffense);

    private static string Situation(DownDistanceState down)
    {
        if (down.IsTryAttempt)
        {
            return "TRY";
        }

        string ordinal = down.Down switch { 1 => "1ST", 2 => "2ND", 3 => "3RD", _ => "4TH" };
        return down.IsGoalToGo
            ? $"{ordinal} & GOAL"
            : $"{ordinal} & {Math.Max(1, (int)MathF.Round(down.YardsToGain)).ToString(CultureInfo.InvariantCulture)}";
    }

    private void Fill(CallCardText text, TeamDefinition offense)
    {
        _style.BorderColor = new Color(offense.PrimaryColorHex);
        _header.Text = text.Header;
        _offense.Text = text.OffenseCall;
        _detail.Text = text.OffenseDetail;
        _defense.Text = text.DefenseCall ?? string.Empty;
        _defense.Visible = text.DefenseCall is not null;
        _insight.Text = text.Insight;
    }

    private static Label AddRow(VBoxContainer rows, Font font, int size, Color color, bool uppercase = false)
    {
        Label label = UiTheme.Text(string.Empty, font, size, color, uppercase);
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        rows.AddChild(label);
        return label;
    }
}

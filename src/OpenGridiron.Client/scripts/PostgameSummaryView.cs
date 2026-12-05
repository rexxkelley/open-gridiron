// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Client;

/// <summary>
/// The match summary: a team-colored score header, the line score, team stat comparison bars, game leaders and the
/// scoring summary. The final-whistle card offers export, rematch and menu; the halftime card (built with
/// <c>halftime: true</c>) shows the first half the same way with one button to start the second. It only reads the
/// committed snapshot and box score it is given.
/// </summary>
internal sealed partial class PostgameSummaryView : CenterContainer
{
    private const float CardWidth = 1060f;
    private const int MaxScoringRows = 5;
    private const float EntranceSeconds = 0.55f;

    private readonly ColorRect _awayStrip;
    private readonly ColorRect _homeStrip;
    private readonly TeamHeader _awayHeader;
    private readonly TeamHeader _homeHeader;
    private readonly Label _resultLabel;
    private readonly Label _resultDetail;
    private readonly GridContainer _lineScore;
    private readonly VBoxContainer _statRows;
    private readonly VBoxContainer _leaderRows;
    private readonly VBoxContainer _scoringRows;
    private readonly Label _exportStatus;
    private readonly List<(ColorRect Away, ColorRect Home, float AwayShare)> _bars = [];
    private Tween? _entrance;

    private readonly bool _halftime;

    public PostgameSummaryView() : this(halftime: false)
    {
    }

    public PostgameSummaryView(bool halftime)
    {
        _halftime = halftime;
        Name = halftime ? "HalftimeModal" : "PostgameModal";
        AnchorRight = 1;
        AnchorBottom = 1;
        Visible = false;

        var card = new PanelContainer { CustomMinimumSize = new Vector2(CardWidth, 0) };
        card.AddThemeStyleboxOverride("panel", CardStyle());
        AddChild(card);

        var outer = new VBoxContainer();
        outer.AddThemeConstantOverride("separation", 0);
        card.AddChild(outer);

        var strips = new HBoxContainer { CustomMinimumSize = new Vector2(0, 4) };
        strips.AddThemeConstantOverride("separation", 0);
        _awayStrip = new ColorRect { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 4) };
        _homeStrip = new ColorRect { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 4) };
        strips.AddChild(_awayStrip);
        strips.AddChild(_homeStrip);
        outer.AddChild(strips);

        var body = new MarginContainer();
        foreach (string side in new[] { "left", "right" })
        {
            body.AddThemeConstantOverride($"margin_{side}", 26);
        }

        body.AddThemeConstantOverride("margin_top", 12);
        body.AddThemeConstantOverride("margin_bottom", 16);
        outer.AddChild(body);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        body.AddChild(column);

        // Score header: away | result | home.
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 18);
        column.AddChild(header);
        _awayHeader = new TeamHeader(mirrored: false);
        header.AddChild(_awayHeader.Root);
        var result = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(150, 0),
            Alignment = BoxContainer.AlignmentMode.Center
        };
        result.AddThemeConstantOverride("separation", 4);
        var finalChip = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        Color pill = halftime ? UiTheme.Accent : UiTheme.Gold;
        finalChip.AddThemeStyleboxOverride("panel", Pill(new Color(pill, 0.16f), new Color(pill, 0.7f)));
        _resultLabel = UiTheme.Text(halftime ? "HALFTIME" : "FINAL", UiTheme.Label, 12, pill, uppercase: true);
        _resultLabel.HorizontalAlignment = HorizontalAlignment.Center;
        finalChip.AddChild(_resultLabel);
        result.AddChild(finalChip);
        _resultDetail = UiTheme.Text(string.Empty, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
        _resultDetail.HorizontalAlignment = HorizontalAlignment.Center;
        result.AddChild(_resultDetail);
        header.AddChild(result);
        _homeHeader = new TeamHeader(mirrored: true);
        header.AddChild(_homeHeader.Root);

        // Line score.
        var lineCard = new PanelContainer();
        lineCard.AddThemeStyleboxOverride("panel", Section());
        _lineScore = new GridContainer();
        _lineScore.AddThemeConstantOverride("h_separation", 0);
        _lineScore.AddThemeConstantOverride("v_separation", 2);
        lineCard.AddChild(_lineScore);
        column.AddChild(lineCard);

        // Team stats | leaders and scoring.
        var split = new HBoxContainer();
        split.AddThemeConstantOverride("separation", 16);
        column.AddChild(split);

        var statsCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1f };
        statsCard.AddThemeStyleboxOverride("panel", Section());
        var statsColumn = new VBoxContainer();
        statsColumn.AddThemeConstantOverride("separation", 6);
        statsColumn.AddChild(SectionTitle("TEAM STATS"));
        _statRows = new VBoxContainer();
        _statRows.AddThemeConstantOverride("separation", 5);
        statsColumn.AddChild(_statRows);
        statsCard.AddChild(statsColumn);
        split.AddChild(statsCard);

        var rightCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1f };
        rightCard.AddThemeStyleboxOverride("panel", Section());
        var rightColumn = new VBoxContainer();
        rightColumn.AddThemeConstantOverride("separation", 6);
        rightColumn.AddChild(SectionTitle("GAME LEADERS"));
        _leaderRows = new VBoxContainer();
        _leaderRows.AddThemeConstantOverride("separation", 4);
        rightColumn.AddChild(_leaderRows);
        rightColumn.AddChild(new Control { CustomMinimumSize = new Vector2(0, 2) });
        rightColumn.AddChild(SectionTitle("SCORING"));
        _scoringRows = new VBoxContainer();
        _scoringRows.AddThemeConstantOverride("separation", 3);
        rightColumn.AddChild(_scoringRows);
        rightCard.AddChild(rightColumn);
        split.AddChild(rightCard);

        _exportStatus = UiTheme.Text(string.Empty, UiTheme.Label, 11, UiTheme.Positive, uppercase: true);
        _exportStatus.HorizontalAlignment = HorizontalAlignment.Center;
        _exportStatus.Visible = false;
        column.AddChild(_exportStatus);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 12);
        column.AddChild(actions);
        if (halftime)
        {
            Rematch = ExhibitionMenuUi.CreateMenuButton("Start 2nd Half", primary: true);
            Rematch.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Rematch.Pressed += () => ContinueRequested?.Invoke();
            actions.AddChild(Rematch);
            return;
        }

        Button export = ExhibitionMenuUi.CreateMenuButton("Export Box Score");
        export.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        export.Pressed += () => ExportRequested?.Invoke();
        actions.AddChild(export);
        Rematch = ExhibitionMenuUi.CreateMenuButton("Rematch", primary: true);
        Rematch.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Rematch.SizeFlagsStretchRatio = 1.4f;
        Rematch.Pressed += () => RematchRequested?.Invoke();
        actions.AddChild(Rematch);
        Button menu = ExhibitionMenuUi.CreateMenuButton("Main Menu");
        menu.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        menu.Pressed += () => MainMenuRequested?.Invoke();
        actions.AddChild(menu);
    }

    public event Action? ExportRequested;
    public event Action? RematchRequested;
    public event Action? MainMenuRequested;
    public event Action? ContinueRequested;

    /// <summary>The primary action: Rematch on the final card, Start 2nd Half at halftime.</summary>
    public Button Rematch { get; }

    internal string ResultTextForCheck => $"{_resultLabel.Text} {_resultDetail.Text}";
    internal int StatRowCountForCheck => _statRows.GetChildCount();
    internal int LineScoreColumnsForCheck => _lineScore.Columns;

    /// <summary>Plain text of the leaders and scoring sections (for checks).</summary>
    internal string LeadersTextForCheck => CollectText(_leaderRows) + " | " + CollectText(_scoringRows);

    public void SetExportStatus(string message)
    {
        _exportStatus.Text = message;
        _exportStatus.Visible = !string.IsNullOrEmpty(message);
    }

    public void Present(ExhibitionSnapshot snapshot, ExhibitionBoxScore box, TeamDefinition home, TeamDefinition away,
        Texture2D? homeLogo, Texture2D? awayLogo)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        Color homeColor = TeamColor(home.PrimaryColorHex, UiTheme.Info);
        Color awayColor = TeamColor(away.PrimaryColorHex, UiTheme.Defense);
        // Two teams in similar colors still read apart: the home side falls back to its secondary color.
        if (ColorDistance(homeColor, awayColor) < 0.18f)
        {
            homeColor = TeamColor(home.SecondaryColorHex, UiTheme.Info);
        }

        _awayStrip.Color = awayColor;
        _homeStrip.Color = homeColor;
        // The final card marks the winner; at halftime the side ahead leads and the trailing side dims.
        int awayScore = snapshot.Score.AwayScore;
        int homeScore = snapshot.Score.HomeScore;
        TeamSide? ahead = _halftime
            ? awayScore == homeScore ? null : awayScore > homeScore ? TeamSide.Away : TeamSide.Home
            : snapshot.IsTie ? null : snapshot.Winner;
        string tag = _halftime ? "LEADS" : "WINNER";
        _awayHeader.Present(away, awayLogo, awayColor, awayScore, "AWAY", ahead == TeamSide.Away,
            ahead == TeamSide.Home, tag);
        _homeHeader.Present(home, homeLogo, homeColor, homeScore, "HOME", ahead == TeamSide.Home,
            ahead == TeamSide.Away, tag);

        int periods = Math.Max(snapshot.Score.HomeQuarterScores.Length, snapshot.Score.AwayQuarterScores.Length);
        TeamDefinition? aheadTeam = ahead is null ? null : ahead == TeamSide.Home ? home : away;
        if (_halftime)
        {
            _resultLabel.Text = "HALFTIME";
            _resultDetail.Text = aheadTeam is null ? "ALL SQUARE" : $"{aheadTeam.Abbreviation} LEADS";
        }
        else
        {
            _resultLabel.Text = periods > 4 ? "FINAL · OT" : "FINAL";
            _resultDetail.Text = aheadTeam is null ? "TIE GAME" : $"{aheadTeam.Abbreviation} WIN";
        }

        BuildLineScore(snapshot.Score, home, away, homeColor, awayColor, playedPeriods: _halftime ? 2 : int.MaxValue);
        BuildStats(box, homeColor, awayColor);
        BuildLeaders(box, home, away, homeColor, awayColor);
        BuildScoring(box, home, away, homeColor, awayColor);
        SetExportStatus(string.Empty);
        PlayEntrance(snapshot.Score.AwayScore, snapshot.Score.HomeScore);
    }

    /// <summary>
    /// A short reveal: the two scores count up and the stat bars grow out from an even split, staggered top to
    /// bottom. Purely cosmetic; every label already holds its final value once the tween is skipped or done.
    /// </summary>
    private void PlayEntrance(int awayScore, int homeScore)
    {
        _entrance?.Kill();
        if (!IsInsideTree())
        {
            return;
        }

        _entrance = CreateTween().SetParallel();
        _entrance.TweenMethod(Callable.From<float>(t => _awayHeader.ShowScore(Mathf.RoundToInt(awayScore * t))),
            0f, 1f, EntranceSeconds).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        _entrance.TweenMethod(Callable.From<float>(t => _homeHeader.ShowScore(Mathf.RoundToInt(homeScore * t))),
            0f, 1f, EntranceSeconds).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        for (int i = 0; i < _bars.Count; i++)
        {
            (ColorRect away, ColorRect home, float awayShare) = _bars[i];
            away.SizeFlagsStretchRatio = 0.5f;
            home.SizeFlagsStretchRatio = 0.5f;
            float delay = 0.12f + i * 0.04f;
            _entrance.TweenProperty(away, "size_flags_stretch_ratio", MathF.Max(0.02f, awayShare), EntranceSeconds)
                .SetDelay(delay).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
            _entrance.TweenProperty(home, "size_flags_stretch_ratio", MathF.Max(0.02f, 1f - awayShare), EntranceSeconds)
                .SetDelay(delay).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        }
    }

    private void BuildLineScore(ScoreState score, TeamDefinition home, TeamDefinition away, Color homeColor, Color awayColor,
        int playedPeriods)
    {
        Clear(_lineScore);
        int periods = Math.Max(4, Math.Max(score.HomeQuarterScores.Length, score.AwayQuarterScores.Length));
        _lineScore.Columns = periods + 2;
        Label corner = Cell(string.Empty, UiTheme.Label, 11, UiTheme.TextMuted, 260, HorizontalAlignment.Left);
        corner.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _lineScore.AddChild(corner);
        for (int q = 0; q < periods; q++)
        {
            string head = q < 4 ? (q + 1).ToString(CultureInfo.InvariantCulture) : q == 4 ? "OT" : $"OT{q - 3}";
            _lineScore.AddChild(Cell(head, UiTheme.Label, 11, UiTheme.TextMuted, 64, HorizontalAlignment.Center));
        }

        _lineScore.AddChild(Cell("T", UiTheme.Label, 11, UiTheme.TextMuted, 72, HorizontalAlignment.Center));
        AddLineScoreRow(away, awayColor, score.AwayQuarterScores, score.AwayScore, periods, playedPeriods,
            score.AwayScore > score.HomeScore);
        AddLineScoreRow(home, homeColor, score.HomeQuarterScores, score.HomeScore, periods, playedPeriods,
            score.HomeScore > score.AwayScore);
    }

    private void AddLineScoreRow(TeamDefinition team, Color color, System.Collections.Immutable.ImmutableArray<int> quarters,
        int total, int periods, int playedPeriods, bool leads)
    {
        var name = new HBoxContainer { CustomMinimumSize = new Vector2(260, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        name.AddThemeConstantOverride("separation", 10);
        name.AddChild(new ColorRect { Color = color, CustomMinimumSize = new Vector2(4, 20) });
        name.AddChild(UiTheme.Text(team.Abbreviation, UiTheme.Heading, 16, UiTheme.TextPrimary));
        name.AddChild(UiTheme.Text($"{team.City} {team.Name}", UiTheme.Body, 13, UiTheme.TextSecondary));
        _lineScore.AddChild(name);
        for (int q = 0; q < periods; q++)
        {
            // Quarters not yet played (the second half, at halftime) read as dashes, not as zeros.
            bool played = q < playedPeriods && !quarters.IsDefault && q < quarters.Length;
            string value = played ? quarters[q].ToString(CultureInfo.InvariantCulture) : "–";
            _lineScore.AddChild(Cell(value, UiTheme.Heading, 16, played ? UiTheme.TextSecondary : UiTheme.TextMuted, 64,
                HorizontalAlignment.Center));
        }

        _lineScore.AddChild(Cell(total.ToString(CultureInfo.InvariantCulture), UiTheme.Display, 20,
            leads ? UiTheme.TextPrimary : UiTheme.TextSecondary, 72, HorizontalAlignment.Center));
    }

    private void BuildStats(ExhibitionBoxScore box, Color homeColor, Color awayColor)
    {
        Clear(_statRows);
        _bars.Clear();
        TeamGameStats a = box.Away;
        TeamGameStats h = box.Home;
        AddStat("TOTAL YARDS", a.TotalYards, h.TotalYards, Whole(a.TotalYards), Whole(h.TotalYards), awayColor, homeColor);
        AddStat("YARDS / PLAY", PerPlay(a), PerPlay(h), Inv($"{PerPlay(a):0.0}"), Inv($"{PerPlay(h):0.0}"),
            awayColor, homeColor);
        AddStat("PASSING", a.NetPassingYards, h.NetPassingYards, Whole(a.NetPassingYards), Whole(h.NetPassingYards),
            awayColor, homeColor);
        AddStat("RUSHING", a.RushingYards, h.RushingYards, Whole(a.RushingYards), Whole(h.RushingYards), awayColor, homeColor);
        AddStat("FIRST DOWNS", a.FirstDowns, h.FirstDowns, Count(a.FirstDowns), Count(h.FirstDowns), awayColor, homeColor);
        AddStat("3RD DOWN", Rate(a.ThirdDownConversions, a.ThirdDownAttempts), Rate(h.ThirdDownConversions, h.ThirdDownAttempts),
            $"{a.ThirdDownConversions}/{a.ThirdDownAttempts}", $"{h.ThirdDownConversions}/{h.ThirdDownAttempts}",
            awayColor, homeColor);
        AddStat("RETURN YARDS", a.ReturnYards, h.ReturnYards, Whole(a.ReturnYards), Whole(h.ReturnYards), awayColor,
            homeColor);
        AddStat("TURNOVERS", a.Turnovers, h.Turnovers, Count(a.Turnovers), Count(h.Turnovers), awayColor, homeColor,
            lowerIsBetter: true);
        AddStat("PENALTIES", a.PenaltyYards, h.PenaltyYards, $"{a.Penalties}-{Whole(a.PenaltyYards)}",
            $"{h.Penalties}-{Whole(h.PenaltyYards)}", awayColor, homeColor, lowerIsBetter: true);
        AddStat("POSSESSION", a.TimeOfPossessionTicks, h.TimeOfPossessionTicks, Clock(a.TimeOfPossessionTicks),
            Clock(h.TimeOfPossessionTicks), awayColor, homeColor);
    }

    private void AddStat(string label, float away, float home, string awayText, string homeText, Color awayColor,
        Color homeColor, bool lowerIsBetter = false)
    {
        bool awayBetter = lowerIsBetter ? away < home : away > home;
        bool homeBetter = lowerIsBetter ? home < away : home > away;
        var row = new VBoxContainer();
        row.AddThemeConstantOverride("separation", 1);
        var labels = new HBoxContainer();
        Label awayValue = UiTheme.Text(awayText, UiTheme.Heading, 14, awayBetter ? UiTheme.TextPrimary : UiTheme.TextSecondary);
        awayValue.CustomMinimumSize = new Vector2(70, 0);
        labels.AddChild(awayValue);
        Label name = UiTheme.Text(label, UiTheme.Label, 10, UiTheme.TextMuted, uppercase: true);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        labels.AddChild(name);
        Label homeValue = UiTheme.Text(homeText, UiTheme.Heading, 14, homeBetter ? UiTheme.TextPrimary : UiTheme.TextSecondary);
        homeValue.CustomMinimumSize = new Vector2(70, 0);
        homeValue.HorizontalAlignment = HorizontalAlignment.Right;
        labels.AddChild(homeValue);
        row.AddChild(labels);

        // Split bar: each side's share of the combined value, in its team color; an even split when both are zero.
        float total = MathF.Max(0f, away) + MathF.Max(0f, home);
        float awayShare = total > 0f ? MathF.Max(0f, away) / total : 0.5f;
        var bar = new HBoxContainer { CustomMinimumSize = new Vector2(0, 4) };
        bar.AddThemeConstantOverride("separation", 2);
        var awayBar = new ColorRect
        {
            Color = new Color(awayColor, awayBetter || total <= 0f ? 1f : 0.45f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = MathF.Max(0.02f, awayShare),
            CustomMinimumSize = new Vector2(0, 4)
        };
        var homeBar = new ColorRect
        {
            Color = new Color(homeColor, homeBetter || total <= 0f ? 1f : 0.45f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = MathF.Max(0.02f, 1f - awayShare),
            CustomMinimumSize = new Vector2(0, 4)
        };
        bar.AddChild(awayBar);
        bar.AddChild(homeBar);
        _bars.Add((awayBar, homeBar, awayShare));
        row.AddChild(bar);
        _statRows.AddChild(row);
    }

    private void BuildLeaders(ExhibitionBoxScore box, TeamDefinition home, TeamDefinition away, Color homeColor,
        Color awayColor)
    {
        Clear(_leaderRows);
        AddLeaderCategory("PASSING", box, home, away, homeColor, awayColor,
            static p => p.PassAttempts > 0 ? p.PassingYards : float.NaN,
            static p => Inv($"{p.PassCompletions}/{p.PassAttempts} · {Whole(p.PassingYards)} YDS · {p.PassingTouchdowns} TD") +
                (p.InterceptionsThrown > 0 ? Inv($" · {p.InterceptionsThrown} INT") : string.Empty));
        AddLeaderCategory("RUSHING", box, home, away, homeColor, awayColor,
            static p => p.RushAttempts > 0 ? p.RushingYards : float.NaN,
            static p => Inv($"{p.RushAttempts} CAR · {Whole(p.RushingYards)} YDS") +
                (p.RushingTouchdowns > 0 ? Inv($" · {p.RushingTouchdowns} TD") : string.Empty));
        AddLeaderCategory("RECEIVING", box, home, away, homeColor, awayColor,
            static p => p.Receptions > 0 ? p.ReceivingYards : float.NaN,
            static p => Inv($"{p.Receptions} REC · {Whole(p.ReceivingYards)} YDS") +
                (p.ReceivingTouchdowns > 0 ? Inv($" · {p.ReceivingTouchdowns} TD") : string.Empty));
        AddLeaderCategory("DEFENSE", box, home, away, homeColor, awayColor,
            static p => DefenseScore(p) > 0f ? DefenseScore(p) : float.NaN,
            static p => Inv($"{p.Tackles} TKL") + (p.Sacks > 0 ? Inv($" · {p.Sacks:0.#} SCK") : string.Empty) +
                (p.Interceptions > 0 ? Inv($" · {p.Interceptions} INT") : string.Empty));
    }

    private static float DefenseScore(PlayerGameStats p) => p.Tackles + p.Sacks * 2f + p.Interceptions * 3f;

    private static string Inv(FormattableString text) => FormattableString.Invariant(text);

    private void AddLeaderCategory(string title, ExhibitionBoxScore box, TeamDefinition home, TeamDefinition away,
        Color homeColor, Color awayColor, Func<PlayerGameStats, float> score, Func<PlayerGameStats, string> line)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        Label head = UiTheme.Text(title, UiTheme.Label, 10, UiTheme.TextMuted, uppercase: true);
        head.CustomMinimumSize = new Vector2(78, 0);
        head.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(head);
        var both = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        both.AddThemeConstantOverride("separation", 1);
        both.AddChild(LeaderLine(Leader(box, TeamSide.Away, score), away, awayColor, line));
        both.AddChild(LeaderLine(Leader(box, TeamSide.Home, score), home, homeColor, line));
        row.AddChild(both);
        _leaderRows.AddChild(row);
    }

    /// <summary>Highest score on a team (NaN means not eligible); ties go to the lower player id.</summary>
    private static PlayerGameStats? Leader(ExhibitionBoxScore box, TeamSide team, Func<PlayerGameStats, float> score)
    {
        PlayerGameStats? best = null;
        float bestScore = float.NegativeInfinity;
        foreach (PlayerGameStats player in box.Players)
        {
            float value = player.Team == team ? score(player) : float.NaN;
            if (float.IsNaN(value))
            {
                continue;
            }

            if (value > bestScore || value == bestScore && best is not null && player.Player.Value < best.Player.Value)
            {
                best = player;
                bestScore = value;
            }
        }

        return best;
    }

    private static HBoxContainer LeaderLine(PlayerGameStats? player, TeamDefinition team, Color color,
        Func<PlayerGameStats, string> line)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        row.AddChild(new ColorRect { Color = color, CustomMinimumSize = new Vector2(3, 14), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        RosterPlayerDefinition? who = player is null ? null : Roster(team, player.Player);
        string name = player is null ? "—"
            : who is null ? $"{team.Abbreviation} #{player.Player.Value}"
            : $"#{who.JerseyNumber} {who.Name}";
        Label nameLabel = UiTheme.Text(name, UiTheme.Heading, 13, player is null ? UiTheme.TextMuted : UiTheme.TextPrimary);
        nameLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        nameLabel.ClipText = true;
        nameLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(nameLabel);
        Label stat = UiTheme.Text(player is null ? string.Empty : line(player), UiTheme.Label, 11, UiTheme.TextSecondary);
        stat.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(stat);
        return row;
    }

    private void BuildScoring(ExhibitionBoxScore box, TeamDefinition home, TeamDefinition away, Color homeColor,
        Color awayColor)
    {
        Clear(_scoringRows);
        if (box.ScoringPlays.IsDefaultOrEmpty)
        {
            _scoringRows.AddChild(UiTheme.Text("No scoring", UiTheme.Body, 12, UiTheme.TextMuted));
            return;
        }

        // A try folds into its touchdown's row, which then shows the score after the try.
        var rows = new List<(ScoringPlaySummary Play, ScoringPlaySummary? Try)>();
        for (int i = 0; i < box.ScoringPlays.Length; i++)
        {
            ScoringPlaySummary play = box.ScoringPlays[i];
            if (play.Kind == ScoringKind.Touchdown && i + 1 < box.ScoringPlays.Length &&
                box.ScoringPlays[i + 1] is { Kind: ScoringKind.ExtraPoint or ScoringKind.TwoPoint } attempt &&
                attempt.Team == play.Team)
            {
                rows.Add((play, attempt));
                i++;
            }
            else
            {
                rows.Add((play, null));
            }
        }

        int start = Math.Max(0, rows.Count - MaxScoringRows);
        if (start > 0)
        {
            _scoringRows.AddChild(UiTheme.Text(string.Create(CultureInfo.InvariantCulture,
                $"+{start} earlier"), UiTheme.Label, 10, UiTheme.TextMuted, uppercase: true));
        }

        for (int i = start; i < rows.Count; i++)
        {
            (ScoringPlaySummary play, ScoringPlaySummary? attempt) = rows[i];
            ScoringPlaySummary final = attempt ?? play;
            bool homeScored = play.Team == TeamSide.Home;
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            Label quarter = UiTheme.Text(play.Quarter <= 4 ? $"Q{play.Quarter}" : "OT", UiTheme.Label, 10, UiTheme.TextMuted);
            quarter.CustomMinimumSize = new Vector2(26, 0);
            row.AddChild(quarter);
            var chip = new PanelContainer();
            chip.AddThemeStyleboxOverride("panel", UiTheme.Fill(homeScored ? homeColor : awayColor, radius: 3, height: 2, width: 10));
            Color chipColor = homeScored ? homeColor : awayColor;
            chip.AddChild(UiTheme.Text((homeScored ? home : away).Abbreviation, UiTheme.Label, 10, UiTheme.ContrastOn(chipColor)));
            row.AddChild(chip);
            string label = ScoringLabel(play) + (attempt is null ? string.Empty
                : attempt.Kind == ScoringKind.TwoPoint ? " · 2-pt good" : " · PAT good");
            Label what = UiTheme.Text(label, UiTheme.Body, 12, UiTheme.TextSecondary);
            what.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            what.ClipText = true;
            what.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            row.AddChild(what);
            row.AddChild(UiTheme.Text(string.Create(CultureInfo.InvariantCulture,
                $"{final.AwayScore}-{final.HomeScore}"), UiTheme.Heading, 13, UiTheme.TextPrimary));
            _scoringRows.AddChild(row);
        }
    }

    private static string ScoringLabel(ScoringPlaySummary play)
    {
        string kind = play.Kind switch
        {
            ScoringKind.Touchdown => "Touchdown",
            ScoringKind.FieldGoal => "Field goal",
            ScoringKind.Safety => "Safety",
            ScoringKind.ExtraPoint => "Extra point",
            ScoringKind.TwoPoint => "2-pt conversion",
            ScoringKind.DefensiveTwoPoint => "Defensive 2-pt",
            _ => play.Kind.ToString()
        };
        string description = play.Description?.Trim() ?? string.Empty;
        // The recorder's description already leads with the kind ("Field goal (Good)"); a made kick needs no "(Good)".
        if (description.EndsWith(" (Good)", StringComparison.OrdinalIgnoreCase))
        {
            description = description[..^" (Good)".Length];
        }

        if (description.Length == 0)
        {
            return kind;
        }

        if (play.Kind == ScoringKind.Touchdown &&
            description.Equals("Touchdown (Returned)", StringComparison.OrdinalIgnoreCase))
        {
            return "Return touchdown";
        }

        return description.StartsWith(kind, StringComparison.OrdinalIgnoreCase) ? description : $"{kind} · {description}";
    }

    private static RosterPlayerDefinition? Roster(TeamDefinition team, PlayerId player)
    {
        if (team.Roster.IsDefaultOrEmpty)
        {
            return null;
        }

        foreach (RosterPlayerDefinition entry in team.Roster)
        {
            if (entry.PlayerId == player)
            {
                return entry;
            }
        }

        return null;
    }

    private static string CollectText(Node node)
    {
        var parts = new List<string>();
        Collect(node, parts);
        return string.Join(' ', parts);

        static void Collect(Node node, List<string> parts)
        {
            if (node is Label { Text.Length: > 0 } label)
            {
                parts.Add(label.Text);
            }

            foreach (Node child in node.GetChildren())
            {
                Collect(child, parts);
            }
        }
    }

    private static void Clear(Node container)
    {
        foreach (Node child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static Label Cell(string text, Font font, int size, Color color, float width, HorizontalAlignment align)
    {
        Label label = UiTheme.Text(text, font, size, color);
        label.CustomMinimumSize = new Vector2(width, 0);
        label.HorizontalAlignment = align;
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }

    private static Label SectionTitle(string text) => UiTheme.Text(text, UiTheme.Label, 11, UiTheme.Accent, uppercase: true);

    private static StyleBoxFlat CardStyle()
    {
        StyleBoxFlat style = UiTheme.Fill(UiTheme.SurfaceSolid, radius: 14);
        style.CornerDetail = 8;
        style.BorderColor = UiTheme.Hairline;
        style.SetBorderWidthAll(1);
        style.ShadowColor = new Color(UiTheme.Ink, 0.72f);
        style.ShadowSize = 1400;
        return style;
    }

    private static StyleBoxFlat Section()
    {
        StyleBoxFlat style = UiTheme.Fill(new Color(1f, 1f, 1f, 0.035f), radius: 10);
        style.BorderColor = new Color(1f, 1f, 1f, 0.06f);
        style.SetBorderWidthAll(1);
        style.ContentMarginLeft = 16;
        style.ContentMarginRight = 16;
        style.ContentMarginTop = 10;
        style.ContentMarginBottom = 12;
        return style;
    }

    private static StyleBoxFlat Pill(Color fill, Color border)
    {
        StyleBoxFlat style = UiTheme.Fill(fill, radius: 12);
        style.BorderColor = border;
        style.SetBorderWidthAll(1);
        style.ContentMarginLeft = 14;
        style.ContentMarginRight = 14;
        style.ContentMarginTop = 3;
        style.ContentMarginBottom = 3;
        return style;
    }

    private static Color TeamColor(string hex, Color fallback)
    {
        Color color = Color.HtmlIsValid(hex) ? new Color(hex) : fallback;
        // Very dark team colors are lifted so their bars stay visible on the dark card.
        return color.Luminance < 0.16f ? color.Lightened(0.35f) : color;
    }

    private static float ColorDistance(Color a, Color b) =>
        MathF.Sqrt((a.R - b.R) * (a.R - b.R) + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B));

    private static float PerPlay(TeamGameStats team) => team.Plays > 0 ? team.TotalYards / team.Plays : 0f;

    private static float Rate(int made, int attempts) => attempts > 0 ? made / (float)attempts : 0f;

    private static string Whole(float yards) => MathF.Round(yards).ToString("0", CultureInfo.InvariantCulture);

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Clock(long ticks)
    {
        long seconds = Math.Max(0, ticks) / ExhibitionMatch.TickRateHz;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    /// <summary>One side of the score header: logo, team name and the big score, mirrored for the home side.</summary>
    private sealed partial class TeamHeader : HBoxContainer
    {
        private readonly TextureRect _logo;
        private readonly Label _city;
        private readonly Label _name;
        private readonly Label _score;
        private readonly Label _side;

        public TeamHeader() : this(false)
        {
        }

        public TeamHeader(bool mirrored)
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill;
            AddThemeConstantOverride("separation", 14);
            _logo = new TextureRect
            {
                CustomMinimumSize = new Vector2(64, 64),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
            };
            var names = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
            names.AddThemeConstantOverride("separation", 0);
            _side = UiTheme.Text(string.Empty, UiTheme.Label, 10, UiTheme.TextMuted, uppercase: true);
            _city = UiTheme.Text(string.Empty, UiTheme.Label, 13, UiTheme.TextSecondary, uppercase: true);
            _name = UiTheme.Text(string.Empty, UiTheme.Display, 26, UiTheme.TextPrimary, uppercase: true);
            foreach (Label label in new[] { _side, _city, _name })
            {
                label.HorizontalAlignment = mirrored ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                names.AddChild(label);
            }

            _score = UiTheme.Text("0", UiTheme.Display, 64, UiTheme.TextPrimary);
            _score.VerticalAlignment = VerticalAlignment.Center;
            _score.CustomMinimumSize = new Vector2(110, 0);
            _score.HorizontalAlignment = mirrored ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Control[] order = mirrored ? [_score, names, _logo] : [_logo, names, _score];
            foreach (Control child in order)
            {
                AddChild(child);
            }
        }

        public HBoxContainer Root => this;

        public void ShowScore(int score) => _score.Text = score.ToString(CultureInfo.InvariantCulture);

        public void Present(TeamDefinition team, Texture2D? logo, Color color, int score, string side, bool winner, bool dimmed,
            string winnerTag)
        {
            _logo.Texture = logo;
            _logo.Modulate = dimmed ? new Color(1f, 1f, 1f, 0.55f) : Colors.White;
            _side.Text = winner ? $"{side} · {winnerTag}" : side;
            _side.AddThemeColorOverride("font_color", winner ? color.Lightened(0.25f) : UiTheme.TextMuted);
            _city.Text = team.City;
            _name.Text = team.Name;
            _name.AddThemeColorOverride("font_color", dimmed ? UiTheme.TextSecondary : UiTheme.TextPrimary);
            ShowScore(score);
            _score.AddThemeColorOverride("font_color", dimmed ? UiTheme.TextMuted : UiTheme.TextPrimary);
        }
    }
}

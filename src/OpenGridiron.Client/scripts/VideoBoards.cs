// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Client;

/// <summary>
/// End-zone video boards showing the live score, clock and situation, with a full-board celebration and a
/// cheer from that team's fans after a score. The boards read committed snapshots and events; they never
/// write match state. The screen is a small 2D scene rendered only when its text changes.
/// </summary>
internal sealed partial class VideoBoards : Node3D
{
    private const int ScreenWidth = 1280;
    private const int ScreenHeight = 448;
    private const int RibbonWidth = 1024;
    private const int RibbonHeight = 64;
    private const float BoardWidth = 34f;
    private const float BoardHeight = BoardWidth * ScreenHeight / ScreenWidth;
    private const double CelebrationSeconds = 6.5;
    private const double CheerSeconds = 9.0;
    private const double SignFlashSeconds = 4.0;
    private const double DefaultRibbonEventSeconds = 5.5;
    private const double ScoreRibbonSeconds = 6.5;
    private const int ScoreFontSize = 210;
    private const float ScoreBoxWidth = 222f;

    private readonly ExhibitionMatch _match;
    private readonly TeamDefinition _home;
    private readonly TeamDefinition _away;
    private readonly Node3D _stadium;

    private SubViewport _screen = null!;
    private SubViewport _ribbonScreen = null!;
    private Label _awayScore = null!;
    private Label _homeScore = null!;
    private Label _period = null!;
    private Label _clock = null!;
    private Label _situation = null!;
    private ColorRect _awayBall = null!;
    private ColorRect _homeBall = null!;
    private ColorRect[] _awayTimeouts = [];
    private ColorRect[] _homeTimeouts = [];
    private Control _celebration = null!;
    private ShaderMaterial _celebrationFill = null!;
    private TextureRect _celebrationLogo = null!;
    private Label _celebrationTitle = null!;
    private Label _celebrationTeam = null!;
    private ColorRect _ribbonBg = null!;
    private ColorRect _ribbonTopRule = null!;
    private ColorRect _ribbonBottomRule = null!;
    private ColorRect _ribbonLeftFlank = null!;
    private ColorRect _ribbonRightFlank = null!;
    private ColorRect _ribbonLeftTrim = null!;
    private ColorRect _ribbonRightTrim = null!;
    private Label _ribbonLabel = null!;

    private BoardState? _shown;
    private int _eventsSeen;
    private double _celebrating;
    private double _cheering;
    private float _cheerPeak;
    private TeamSide _cheerSide;
    private double _signing;
    private TeamSide _signSide;
    private double _ribbonSeconds;
    private int _ribbonPriority;
    private string _activeEventRibbon = string.Empty;
    private TeamSide? _activeEventRibbonTeam;
    private float _activeEventScrollSpeed = 2.4f;
    private string _shownRibbonMessage = string.Empty;
    private TeamSide? _shownRibbonTeam;
    private bool _shownRibbonActive;
    private bool _ribbonInitialized;

    internal string RibbonMessageForCheck => _shownRibbonMessage;
    internal TeamSide? RibbonTeamForCheck => _shownRibbonTeam;
    internal bool RibbonActiveForCheck => _shownRibbonActive;
    internal float HomeCheerForCheck { get; private set; }
    internal float AwayCheerForCheck { get; private set; }
    internal float HomeSignForCheck { get; private set; }
    internal float AwaySignForCheck { get; private set; }

    public VideoBoards(ExhibitionMatch match, TeamDefinition home, TeamDefinition away, Node3D stadium)
    {
        Name = "VideoBoards";
        _match = match;
        _home = home;
        _away = away;
        _stadium = stadium;
    }

    public override void _Ready()
    {
        _screen = new SubViewport
        {
            Name = "VideoBoardScreen",
            Size = new Vector2I(ScreenWidth, ScreenHeight),
            Disable3D = true,
            TransparentBg = false,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.LinearWithMipmaps,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once
        };
        AddChild(_screen);
        _screen.AddChild(BuildScoreboard());
        _celebration = BuildCelebration();
        _screen.AddChild(_celebration);

        _ribbonScreen = new SubViewport
        {
            Name = "RibbonBoardScreen",
            Size = new Vector2I(RibbonWidth, RibbonHeight),
            Disable3D = true,
            TransparentBg = false,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.LinearWithMipmaps,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once
        };
        AddChild(_ribbonScreen);
        _ribbonScreen.AddChild(BuildRibbonBanner());

        StadiumPresentation.SetCrowdTrimColors(_stadium, new Color(_home.SecondaryColorHex),
            new Color(_away.SecondaryColorHex));
        StadiumPresentation.BindRibbonTexture(_stadium, _ribbonScreen.GetTexture());

        Material screen = ScreenMaterial(_screen.GetTexture());
        foreach (Node mount in _stadium.GetChildren())
        {
            if (mount is Marker3D marker && marker.Name.ToString().StartsWith("VideoBoardMount", StringComparison.Ordinal))
            {
                AddBoard(marker.GlobalTransform, screen);
            }
        }

        _eventsSeen = _match.Events.Count;
        Refresh();
        RefreshRibbon();
    }

    public override void _Process(double delta) => SyncForCheck(delta);

    /// <summary>
    /// Reads newly committed match events and current snapshot state to update the scoreboard, ribbon fascia and
    /// crowd cheer/sign uniforms without mutating simulation state.
    /// </summary>
    internal void SyncForCheck(double delta = 0)
    {
        // React to events committed since the last frame. A shorter event list means a new match.
        var events = _match.Events;
        if (events.Count < _eventsSeen)
        {
            _eventsSeen = 0;
            _celebrating = 0;
            _cheering = 0;
            _signing = 0;
            _ribbonSeconds = 0;
            _ribbonPriority = 0;
            _activeEventRibbon = string.Empty;
            _activeEventRibbonTeam = null;
            _celebration.Visible = false;
            _screen.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            UpdateCrowdAtmosphere();
        }

        for (int i = _eventsSeen; i < events.Count; i++)
        {
            React(events[i]);
        }

        _eventsSeen = events.Count;
        if (_celebrating > 0 && delta > 0)
        {
            _celebrating -= delta;
            AnimateCelebration();
            if (_celebrating <= 0)
            {
                _celebration.Visible = false;
                _screen.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            }
        }

        bool crowdWasActive = _cheering > 0 || _signing > 0;
        if (delta > 0 && crowdWasActive)
        {
            _cheering = Math.Max(0, _cheering - delta);
            _signing = Math.Max(0, _signing - delta);
            UpdateCrowdAtmosphere();
        }

        if (_ribbonSeconds > 0 && delta > 0)
        {
            _ribbonSeconds = Math.Max(0, _ribbonSeconds - delta);
            if (_ribbonSeconds <= 0)
            {
                _ribbonPriority = 0;
                _activeEventRibbon = string.Empty;
                _activeEventRibbonTeam = null;
            }
        }

        Refresh();
        RefreshRibbon();
    }

    /// <summary>
    /// Optional hook for <see cref="ExhibitionController"/> to forward projected broadcast result cues
    /// (such as <see cref="ResultCueCategory.Sack"/>) to the LED ribbon fascia.
    /// </summary>
    internal void OnResultCue(ExhibitionResultCue cue)
    {
        ArgumentNullException.ThrowIfNull(cue);
        if (cue.Category != ResultCueCategory.Sack)
        {
            return;
        }

        // Defending team made the sack; only celebrate if a higher-priority turnover did not already commit.
        TeamSide defender = _match.Snapshot.Possession == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Cheer(defender, 0.65f);
        ShowRibbonEvent("SACK", defender, 4.0, priority: 65, scrollSpeed: 2.8f);
        RefreshRibbon();
    }

    /// <summary>Shows a score celebration for <paramref name="team"/> now (review captures use this too).</summary>
    public void Celebrate(TeamSide team, string title)
    {
        TeamDefinition definition = team == TeamSide.Home ? _home : _away;
        var primary = new Color(definition.PrimaryColorHex);
        _celebrationFill.SetShaderParameter("team", primary);
        _celebrationFill.SetShaderParameter("trim", new Color(definition.SecondaryColorHex));
        _celebrationLogo.Texture = StadiumPresentation.TeamLogo(definition, 1.5f);
        _celebrationTitle.Text = title;
        _celebrationTitle.AddThemeColorOverride("font_color", UiTheme.ContrastOn(primary));
        _celebrationTeam.Text = $"{definition.City} {definition.Name}".ToUpperInvariant();
        _celebrationTeam.AddThemeColorOverride("font_color", UiTheme.ContrastOn(primary));
        _celebration.Visible = true;
        _celebrating = CelebrationSeconds;
        _screen.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        Cheer(team, 1f);
        FlashSigns(team);
        ShowRibbonEvent(title, team, ScoreRibbonSeconds, priority: 100, scrollSpeed: 2.9f);
        RefreshRibbon();
    }

    private void React(ExhibitionEvent ev)
    {
        switch (ev.Kind)
        {
            case ExhibitionEventKind.Touchdown when ev.Team is { } team:
                Celebrate(team, "TOUCHDOWN");
                break;
            case ExhibitionEventKind.FieldGoalGood when ev.Team is { } team:
                Celebrate(team, "FIELD GOAL");
                break;
            case ExhibitionEventKind.Safety when ev.Team is { } team:
                Celebrate(team, "SAFETY");
                break;
            case ExhibitionEventKind.ExtraPointGood when ev.Team is { } team:
                Cheer(team, 0.6f);
                FlashSigns(team);
                ShowRibbonEvent("EXTRA POINT", team, 4.0, priority: 70, scrollSpeed: 2.4f);
                break;
            case ExhibitionEventKind.TwoPointGood when ev.Team is { } team:
                Cheer(team, 0.75f);
                FlashSigns(team);
                ShowRibbonEvent("2-PT CONVERSION", team, 4.5, priority: 70, scrollSpeed: 2.6f);
                break;
            case ExhibitionEventKind.Turnover when ev.Team is { } team:
                Cheer(team, 0.8f);
                string turnoverTitle = ev.Ruling?.OutcomeKind switch
                {
                    PlayOutcomeKind.Interception => "INTERCEPTION",
                    PlayOutcomeKind.Fumble => "FUMBLE RECOVERY",
                    _ => "TURNOVER"
                };
                ShowRibbonEvent(turnoverTitle, team, DefaultRibbonEventSeconds, priority: 80, scrollSpeed: 2.8f);
                break;
            case ExhibitionEventKind.TurnoverOnDowns:
                TeamSide taker = ev.Team ?? _match.Snapshot.Possession;
                Cheer(taker, 0.65f);
                ShowRibbonEvent("TURNOVER ON DOWNS", taker, DefaultRibbonEventSeconds, priority: 80, scrollSpeed: 2.6f);
                break;
            case ExhibitionEventKind.FirstDown when ev.Team is { } team:
                Cheer(team, 0.35f);
                ShowRibbonEvent("FIRST DOWN", team, 4.2, priority: 50, scrollSpeed: 2.3f);
                break;
            case ExhibitionEventKind.FieldGoalMissed:
            case ExhibitionEventKind.ExtraPointMissed:
                ShowRibbonEvent("NO GOOD", team: null, 4.0, priority: 50, scrollSpeed: 2.0f);
                break;
            case ExhibitionEventKind.TwoPointFailed:
                ShowRibbonEvent("2-PT FAILED", team: null, 4.0, priority: 50, scrollSpeed: 2.0f);
                break;
            case ExhibitionEventKind.TwoMinuteWarning:
                ShowRibbonEvent("TWO-MINUTE WARNING", team: null, 4.5, priority: 50, scrollSpeed: 2.2f);
                break;
            case ExhibitionEventKind.Halftime:
                ShowRibbonEvent("HALFTIME", team: null, 6.0, priority: 60, scrollSpeed: 1.8f);
                break;
            case ExhibitionEventKind.GameFinal:
                ShowRibbonEvent("FINAL", _match.Snapshot.Winner, 8.0, priority: 60, scrollSpeed: 1.8f);
                break;
        }
    }

    private void Cheer(TeamSide team, float peak)
    {
        // A bigger moment replaces a smaller one; a smaller one never cuts a bigger cheer short.
        float current = _cheering > 0 ? _cheerPeak * (float)Math.Clamp(_cheering / (CheerSeconds * 0.55), 0, 1) : 0f;
        if (peak < current)
        {
            return;
        }

        _cheerSide = team;
        _cheerPeak = peak;
        _cheering = CheerSeconds;
        UpdateCrowdAtmosphere();
    }

    private void FlashSigns(TeamSide team)
    {
        _signSide = team;
        _signing = SignFlashSeconds;
        UpdateCrowdAtmosphere();
    }

    private void UpdateCrowdAtmosphere()
    {
        float cheerLevel = _cheering > 0
            ? _cheerPeak * (float)Math.Clamp(_cheering / (CheerSeconds * 0.55), 0, 1)
            : 0f;
        float signLevel = _signing > 0
            ? (float)Math.Clamp(_signing / (SignFlashSeconds * 0.45), 0, 1)
            : 0f;
        HomeCheerForCheck = cheerLevel > 0f && _cheerSide == TeamSide.Home ? cheerLevel : 0f;
        AwayCheerForCheck = cheerLevel > 0f && _cheerSide == TeamSide.Away ? cheerLevel : 0f;
        HomeSignForCheck = signLevel > 0f && _signSide == TeamSide.Home ? signLevel : 0f;
        AwaySignForCheck = signLevel > 0f && _signSide == TeamSide.Away ? signLevel : 0f;
        StadiumPresentation.CheerCrowd(_stadium, HomeCheerForCheck, AwayCheerForCheck,
            HomeSignForCheck, AwaySignForCheck);
    }

    private void ShowRibbonEvent(string message, TeamSide? team, double durationSeconds, int priority, float scrollSpeed)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        if (_ribbonSeconds > 0 && priority < _ribbonPriority)
        {
            return;
        }

        _ribbonPriority = priority;
        _ribbonSeconds = durationSeconds;
        _activeEventRibbon = message.Trim().ToUpperInvariant();
        _activeEventRibbonTeam = team;
        _activeEventScrollSpeed = scrollSpeed;
    }

    private void RefreshRibbon()
    {
        string message = string.Empty;
        TeamSide? team = null;
        bool active = false;
        float scrollSpeed = 2.4f;

        if (_ribbonSeconds > 0 && !string.IsNullOrEmpty(_activeEventRibbon))
        {
            active = true;
            message = _activeEventRibbon;
            team = _activeEventRibbonTeam;
            scrollSpeed = _activeEventScrollSpeed;
        }
        else
        {
            ExhibitionSnapshot snapshot = _match.Snapshot;
            if (snapshot.Phase == ExhibitionPhase.Halftime)
            {
                active = true;
                message = "HALFTIME";
                scrollSpeed = 1.8f;
            }
            else if (snapshot.Phase == ExhibitionPhase.Final)
            {
                active = true;
                message = "FINAL";
                team = snapshot.Winner;
                scrollSpeed = 1.8f;
            }
            else
            {
                bool thirdDownHomeDefense = snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap
                    or ExhibitionPhase.LivePlay &&
                    !snapshot.Config.NeutralSite &&
                    snapshot.Possession == TeamSide.Away &&
                    !snapshot.DownDistance.IsKickoff &&
                    !snapshot.DownDistance.IsTryAttempt &&
                    snapshot.DownDistance.Down == 3;
                if (thirdDownHomeDefense)
                {
                    active = true;
                    message = "DEFENSE";
                    team = TeamSide.Home;
                    scrollSpeed = 1.5f;
                }
            }
        }

        if (_ribbonInitialized && _shownRibbonActive == active && _shownRibbonMessage == message &&
            _shownRibbonTeam == team)
        {
            return;
        }

        _ribbonInitialized = true;
        _shownRibbonActive = active;
        _shownRibbonMessage = message;
        _shownRibbonTeam = team;

        Color primary;
        Color trim;
        Color accent;
        if (team is { } side)
        {
            TeamDefinition def = side == TeamSide.Home ? _home : _away;
            primary = new Color(def.PrimaryColorHex);
            trim = new Color(def.SecondaryColorHex);
            accent = new Color(def.AccentColorHex);
        }
        else
        {
            primary = new Color("#101826");
            trim = UiTheme.Gold;
            accent = UiTheme.Gold;
        }

        Color bg = primary.Darkened(0.32f);
        _ribbonBg.Color = bg;
        _ribbonTopRule.Color = trim;
        _ribbonBottomRule.Color = trim;
        _ribbonLeftFlank.Color = primary.Lightened(0.12f);
        _ribbonRightFlank.Color = primary.Lightened(0.12f);
        _ribbonLeftTrim.Color = accent;
        _ribbonRightTrim.Color = accent;
        _ribbonLabel.Text = message;
        _ribbonLabel.AddThemeColorOverride("font_color", UiTheme.ContrastOn(bg));
        _ribbonScreen.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;

        StadiumPresentation.SetRibbonBoardState(_stadium, active, primary, accent, scrollSpeed);
    }

    private Control BuildRibbonBanner()
    {
        var root = new Control { Size = new Vector2(RibbonWidth, RibbonHeight) };
        _ribbonBg = new ColorRect { Size = root.Size, Color = new Color("#101826") };
        root.AddChild(_ribbonBg);
        _ribbonTopRule = new ColorRect { Position = Vector2.Zero, Size = new Vector2(RibbonWidth, 5) };
        root.AddChild(_ribbonTopRule);
        _ribbonBottomRule = new ColorRect { Position = new Vector2(0, RibbonHeight - 5), Size = new Vector2(RibbonWidth, 5) };
        root.AddChild(_ribbonBottomRule);
        _ribbonLeftFlank = new ColorRect { Position = new Vector2(0, 5), Size = new Vector2(56, RibbonHeight - 10) };
        root.AddChild(_ribbonLeftFlank);
        _ribbonRightFlank = new ColorRect { Position = new Vector2(RibbonWidth - 56, 5), Size = new Vector2(56, RibbonHeight - 10) };
        root.AddChild(_ribbonRightFlank);
        _ribbonLeftTrim = new ColorRect { Position = new Vector2(56, 5), Size = new Vector2(14, RibbonHeight - 10) };
        root.AddChild(_ribbonLeftTrim);
        _ribbonRightTrim = new ColorRect { Position = new Vector2(RibbonWidth - 70, 5), Size = new Vector2(14, RibbonHeight - 10) };
        root.AddChild(_ribbonRightTrim);
        _ribbonLabel = AddLabel(root, UiTheme.Heading, 42, UiTheme.TextPrimary,
            new Rect2(76, 4, RibbonWidth - 152, RibbonHeight - 8));
        _ribbonLabel.AddThemeConstantOverride("outline_size", 6);
        _ribbonLabel.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.55f));
        return root;
    }

    // Everything the board shows; it re-renders only when this changes (about once a second while the clock runs).
    private readonly record struct BoardState(int Away, int Home, ExhibitionPhase Phase, int Quarter, bool Overtime,
        int OvertimePeriod, int Seconds, DownDistanceState Situation, TeamSide Possession, int AwayTimeouts,
        int HomeTimeouts);

    private void Refresh()
    {
        ExhibitionSnapshot snapshot = _match.Snapshot;
        GameClockState clock = snapshot.GameClock;
        int seconds = Math.Max(0, (clock.RemainingTicks + 59) / 60);
        var state = new BoardState(snapshot.Score.AwayScore, snapshot.Score.HomeScore, snapshot.Phase, clock.Quarter,
            clock.IsOvertime, clock.OvertimePeriod, seconds, snapshot.DownDistance, snapshot.Possession,
            snapshot.Score.AwayTimeouts, snapshot.Score.HomeTimeouts);
        if (_shown == state)
        {
            return;
        }

        _shown = state;
        string period = snapshot.Phase switch
        {
            ExhibitionPhase.Final => "FINAL",
            ExhibitionPhase.Halftime => "HALFTIME",
            _ when clock.IsOvertime => clock.OvertimePeriod > 1
                ? string.Create(CultureInfo.InvariantCulture, $"OT{clock.OvertimePeriod}")
                : "OT",
            _ => clock.Quarter switch { 1 => "1ST", 2 => "2ND", 3 => "3RD", _ => "4TH" }
        };
        bool showClock = snapshot.Phase is not (ExhibitionPhase.Final or ExhibitionPhase.Halftime);
        string situation = !showClock || snapshot.Phase is ExhibitionPhase.Setup or ExhibitionPhase.CoinToss
            ? string.Empty
            : SituationDisplayFormatter.FormatDownDistance(snapshot);
        int maxTimeouts = clock.IsOvertime ? snapshot.Config.Ruleset.OvertimeTimeouts : snapshot.Config.Ruleset.TimeoutsPerHalf;
        ShowScore(_awayScore, snapshot.Score.AwayScore);
        ShowScore(_homeScore, snapshot.Score.HomeScore);
        _period.Text = period;
        _clock.Text = showClock ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}") : "";
        _situation.Text = situation;
        _awayBall.Visible = showClock && snapshot.Possession == TeamSide.Away;
        _homeBall.Visible = showClock && snapshot.Possession == TeamSide.Home;
        ShowTimeouts(_awayTimeouts, snapshot.Score.AwayTimeouts, maxTimeouts);
        ShowTimeouts(_homeTimeouts, snapshot.Score.HomeTimeouts, maxTimeouts);
        if (_celebrating <= 0)
        {
            _screen.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        }
    }

    private static void ShowTimeouts(ColorRect[] pips, int remaining, int max)
    {
        for (int i = 0; i < pips.Length; i++)
        {
            pips[i].Visible = i < max;
            pips[i].Color = i < remaining ? UiTheme.Gold : new Color(1f, 1f, 1f, 0.16f);
        }
    }

    private void AnimateCelebration()
    {
        float t = (float)(CelebrationSeconds - _celebrating);
        // Slam in, then a slow pulse; the whole overlay flashes white for its first moments.
        float slam = 1f + 0.3f * MathF.Exp(-t * 9f);
        _celebrationTitle.Scale = Vector2.One * (slam + 0.025f * MathF.Sin(t * 5f));
        _celebration.Modulate = Colors.White.Lerp(new Color(2.2f, 2.2f, 2.2f), MathF.Exp(-t * 6f));
        _celebrationLogo.Rotation = 0.06f * MathF.Sin(t * 2.6f);
        _celebrationFill.SetShaderParameter("time", t);
    }

    private Control BuildScoreboard()
    {
        var root = new Control { Size = new Vector2(ScreenWidth, ScreenHeight) };
        root.AddChild(new ColorRect { Size = root.Size, Color = new Color("#03050a") });
        _awayScore = AddTeamPanel(root, _away, left: true, out _awayBall, out _awayTimeouts);
        _homeScore = AddTeamPanel(root, _home, left: false, out _homeBall, out _homeTimeouts);

        // Centre column: period, game clock and the down and distance.
        _period = AddLabel(root, UiTheme.Heading, 52, UiTheme.Gold, new Rect2(470, 26, 340, 64));
        _clock = AddLabel(root, UiTheme.Display, 108, UiTheme.TextPrimary, new Rect2(470, 88, 340, 140));
        _situation = AddLabel(root, UiTheme.Heading, 30, new Color("#ffb347"), new Rect2(470, 246, 340, 52));

        // Bottom ribbon: both team names.
        root.AddChild(new ColorRect { Position = new Vector2(0, 336), Size = new Vector2(ScreenWidth, 112), Color = new Color("#0b111b") });
        root.AddChild(new ColorRect { Position = new Vector2(0, 336), Size = new Vector2(ScreenWidth, 4), Color = new Color(1, 1, 1, 0.12f) });
        AddLabel(root, UiTheme.Heading, 50, UiTheme.TextPrimary, new Rect2(24, 352, 600, 80), $"{_away.City} {_away.Name}".ToUpperInvariant(),
            HorizontalAlignment.Left);
        AddLabel(root, UiTheme.Heading, 50, UiTheme.TextPrimary, new Rect2(656, 352, 600, 80), $"{_home.City} {_home.Name}".ToUpperInvariant(),
            HorizontalAlignment.Right);
        return root;
    }

    private static Label AddTeamPanel(Control root, TeamDefinition team, bool left, out ColorRect ball, out ColorRect[] timeouts)
    {
        var primary = new Color(team.PrimaryColorHex);
        float x = left ? 0 : 810;
        var panel = new Control { Position = new Vector2(x, 0), Size = new Vector2(470, 336) };
        root.AddChild(panel);
        panel.AddChild(new ColorRect { Size = panel.Size, Color = primary.Darkened(0.55f) });
        // Team colour washes in from the outer edge.
        var wash = new GradientTexture2D
        {
            Gradient = new Gradient { Colors = [primary.Darkened(0.1f), primary.Darkened(0.55f)], Offsets = [0f, 1f] },
            FillFrom = new Vector2(left ? 0 : 1, 0.5f),
            FillTo = new Vector2(left ? 1 : 0, 0.5f),
            Width = 64,
            Height = 4
        };
        panel.AddChild(new TextureRect { Size = panel.Size, Texture = wash, StretchMode = TextureRect.StretchModeEnum.Scale });
        panel.AddChild(new ColorRect
        {
            Size = new Vector2(470, 8),
            Color = new Color(team.SecondaryColorHex)
        });
        panel.AddChild(new TextureRect
        {
            Position = new Vector2(left ? 18 : 222, 46),
            Size = new Vector2(230, 230),
            Texture = StadiumPresentation.TeamLogo(team, 1f),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        });
        Label score = AddLabel(panel, UiTheme.Display, ScoreFontSize, UiTheme.ContrastOn(primary.Darkened(0.4f)),
            new Rect2(left ? 248 : 0, 20, ScoreBoxWidth, 250), "0");
        // Never trim a score to "1…": the font shrinks to fit instead (ShowScore).
        score.ClipText = false;
        score.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        ball = new ColorRect { Position = new Vector2(left ? 268 : 20, 286), Size = new Vector2(182, 10), Color = new Color("#ffb347") };
        panel.AddChild(ball);
        var pips = new ColorRect[3];
        for (int i = 0; i < pips.Length; i++)
        {
            pips[i] = new ColorRect { Position = new Vector2((left ? 268 : 20) + i * 64, 306), Size = new Vector2(54, 12) };
            panel.AddChild(pips[i]);
        }

        timeouts = pips;
        return score;
    }

    private static void ShowScore(Label label, int score)
    {
        string text = score.ToString(CultureInfo.InvariantCulture);
        if (label.Text == text)
        {
            return;
        }

        label.Text = text;
        label.AddThemeFontSizeOverride("font_size", FitScoreFontSize(text));
    }

    /// <summary>
    /// Largest font size, up to <see cref="ScoreFontSize"/>, at which <paramref name="text"/> fits the score box
    /// with a little margin. Two- and three-digit scores shrink rather than clip.
    /// </summary>
    internal static int FitScoreFontSize(string text)
    {
        const float usable = ScoreBoxWidth - 18f;
        float measured = UiTheme.Display.GetStringSize(text, HorizontalAlignment.Left, -1, ScoreFontSize).X;
        if (measured <= 1f)
        {
            measured = text.Length * ScoreFontSize * 0.62f; // No text server: assume a typical display digit.
        }

        return measured <= usable ? ScoreFontSize : Math.Max(64, (int)MathF.Floor(ScoreFontSize * usable / measured));
    }

    internal string AwayScoreTextForCheck => _awayScore.Text;
    internal int AwayScoreFontSizeForCheck => _awayScore.GetThemeFontSize("font_size");

    private Control BuildCelebration()
    {
        var root = new Control { Size = new Vector2(ScreenWidth, ScreenHeight), Visible = false };
        _celebrationFill = new ShaderMaterial { Shader = new Shader { Code = CelebrationShaderCode } };
        root.AddChild(new ColorRect { Size = root.Size, Material = _celebrationFill });
        _celebrationLogo = new TextureRect
        {
            Position = new Vector2(40, 54),
            Size = new Vector2(340, 340),
            PivotOffset = new Vector2(170, 170),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        root.AddChild(_celebrationLogo);
        _celebrationTitle = AddLabel(root, UiTheme.Display, 118, UiTheme.TextPrimary, new Rect2(380, 70, 880, 220));
        _celebrationTitle.PivotOffset = new Vector2(440, 110);
        _celebrationTitle.ClipText = false;
        _celebrationTitle.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        _celebrationTitle.AddThemeConstantOverride("outline_size", 10);
        _celebrationTitle.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.35f));
        _celebrationTeam = AddLabel(root, UiTheme.Heading, 54, UiTheme.TextPrimary, new Rect2(380, 300, 880, 80));
        return root;
    }

    private static Label AddLabel(Control parent, Font font, int size, Color color, Rect2 rect, string text = "",
        HorizontalAlignment align = HorizontalAlignment.Center)
    {
        Label label = UiTheme.Text(text, font, size, color);
        label.Position = rect.Position;
        label.Size = rect.Size;
        label.HorizontalAlignment = align;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        parent.AddChild(label);
        return label;
    }

    private void AddBoard(Transform3D mount, Material screen)
    {
        var board = new Node3D { Name = "VideoBoard" };
        AddChild(board);
        board.GlobalTransform = mount;
        board.AddChild(new MeshInstance3D
        {
            Name = "Screen",
            Mesh = new QuadMesh { Size = new Vector2(BoardWidth, BoardHeight), Material = screen },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });

        // Housing with a slim bezel, and hangers up into the canopy.
        var steel = new StandardMaterial3D { AlbedoColor = new Color("#0b0d11"), Roughness = 0.6f, Metallic = 0.4f };
        board.AddChild(new MeshInstance3D
        {
            Name = "Housing",
            Position = new Vector3(0, 0, -0.75f),
            Mesh = new BoxMesh { Size = new Vector3(BoardWidth + 0.9f, BoardHeight + 0.9f, 1.4f), Material = steel },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        foreach (float x in new[] { -BoardWidth * 0.3f, BoardWidth * 0.3f })
        {
            board.AddChild(new MeshInstance3D
            {
                Position = new Vector3(x, BoardHeight * 0.5f + 1.6f, -0.75f),
                Mesh = new BoxMesh { Size = new Vector3(0.35f, 2.6f, 0.35f), Material = steel },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
    }

    private static ShaderMaterial ScreenMaterial(Texture2D content)
    {
        var material = new ShaderMaterial { Shader = new Shader { Code = ScreenShaderCode } };
        material.SetShaderParameter("content", content);
        material.SetShaderParameter("pixels", new Vector2(ScreenWidth, ScreenHeight));
        return material;
    }

    private const string ScreenShaderCode = """
        shader_type spatial;
        render_mode diffuse_burley, specular_schlick_ggx, shadows_disabled;

        uniform sampler2D content : source_color, filter_linear, repeat_disable;
        uniform vec2 pixels = vec2(1280.0, 448.0);
        uniform float energy = 1.6;

        void fragment() {
            // Viewport textures have no mipmaps and the board is usually seen small: average four rotated-grid
            // taps across the pixel footprint so text stays steady instead of shimmering.
            vec2 dx = dFdx(UV);
            vec2 dy = dFdy(UV);
            vec3 c = texture(content, UV + dx * 0.375 + dy * 0.125).rgb;
            c += texture(content, UV - dx * 0.375 - dy * 0.125).rgb;
            c += texture(content, UV + dx * 0.125 - dy * 0.375).rgb;
            c += texture(content, UV - dx * 0.125 + dy * 0.375).rgb;
            c *= 0.25;
            // LED pitch: dark gaps between diodes, faded out once a diode is smaller than a pixel.
            vec2 cells = UV * pixels;
            float span = max(length(dFdx(cells)), length(dFdy(cells)));
            vec2 f = abs(fract(cells) - 0.5);
            float diode = smoothstep(0.5, 0.32, max(f.x, f.y));
            c *= mix(1.0, 0.25 + 0.95 * diode, clamp(1.0 - span * 1.4, 0.0, 1.0));
            // Glossy black face: floodlights reflect in it, and the image is emitted.
            ALBEDO = vec3(0.012);
            ROUGHNESS = 0.3;
            SPECULAR = 0.45;
            EMISSION = c * energy;
        }
        """;

    private const string CelebrationShaderCode = """
        shader_type canvas_item;

        uniform vec3 team : source_color = vec3(0.1, 0.3, 0.7);
        uniform vec3 trim : source_color = vec3(0.9);
        uniform float time = 0.0;

        void fragment() {
            vec2 p = UV * vec2(1280.0, 448.0) / 448.0;
            // Diagonal bands sweep across the team colour, with a bright trim-coloured edge racing through.
            float bands = step(0.5, fract((p.x - p.y * 0.45) * 2.2 - time * 1.4));
            vec3 col = mix(team * 0.82, team * 1.12, bands);
            float sweep = exp(-pow((p.x - p.y * 0.45 - mod(time * 3.2, 5.0) + 1.0) * 5.0, 2.0));
            col = mix(col, trim, sweep * 0.55);
            // Darker toward the edges so the title holds the eye.
            col *= 1.0 - 0.35 * pow(abs(UV.y - 0.5) * 2.0, 2.0);
            COLOR = vec4(col, 1.0);
        }
        """;
}

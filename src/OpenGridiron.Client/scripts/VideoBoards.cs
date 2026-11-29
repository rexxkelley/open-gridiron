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
    private const float BoardWidth = 34f;
    private const float BoardHeight = BoardWidth * ScreenHeight / ScreenWidth;
    private const double CelebrationSeconds = 6.5;
    private const double CheerSeconds = 9.0;

    private readonly ExhibitionMatch _match;
    private readonly TeamDefinition _home;
    private readonly TeamDefinition _away;
    private readonly Node3D _stadium;

    private SubViewport _screen = null!;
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

    private BoardState? _shown;
    private int _eventsSeen;
    private double _celebrating;
    private double _cheering;
    private float _cheerPeak;
    private TeamSide _cheerSide;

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
    }

    public override void _Process(double delta)
    {
        // React to scoring events committed since the last frame. A shorter event list means a new match.
        var events = _match.Events;
        if (events.Count < _eventsSeen)
        {
            _eventsSeen = 0;
        }

        for (int i = _eventsSeen; i < events.Count; i++)
        {
            if (events[i].Team is { } team)
            {
                React(events[i].Kind, team);
            }
        }

        _eventsSeen = events.Count;
        if (_celebrating > 0)
        {
            _celebrating -= delta;
            AnimateCelebration();
            if (_celebrating <= 0)
            {
                _celebration.Visible = false;
                _screen.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            }
        }

        if (_cheering > 0)
        {
            _cheering = Math.Max(0, _cheering - delta);
            // Full voice for a few seconds, then settling back down.
            float level = _cheerPeak * (float)Math.Clamp(_cheering / (CheerSeconds * 0.55), 0, 1);
            StadiumPresentation.CheerCrowd(_stadium, _cheerSide == TeamSide.Home ? level : 0f,
                _cheerSide == TeamSide.Away ? level : 0f);
        }

        Refresh();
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
    }

    private void React(ExhibitionEventKind kind, TeamSide team)
    {
        switch (kind)
        {
            case ExhibitionEventKind.Touchdown:
                Celebrate(team, "TOUCHDOWN");
                break;
            case ExhibitionEventKind.FieldGoalGood:
                Celebrate(team, "FIELD GOAL");
                break;
            case ExhibitionEventKind.Safety:
                Celebrate(team, "SAFETY");
                break;
            case ExhibitionEventKind.ExtraPointGood:
            case ExhibitionEventKind.TwoPointGood:
                Cheer(team, 0.6f);
                break;
            case ExhibitionEventKind.Turnover:
            case ExhibitionEventKind.FirstDown:
                Cheer(team, kind == ExhibitionEventKind.Turnover ? 0.8f : 0.35f);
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
        _awayScore.Text = snapshot.Score.AwayScore.ToString(CultureInfo.InvariantCulture);
        _homeScore.Text = snapshot.Score.HomeScore.ToString(CultureInfo.InvariantCulture);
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
        Label score = AddLabel(panel, UiTheme.Display, 210, UiTheme.ContrastOn(primary.Darkened(0.4f)),
            new Rect2(left ? 248 : 0, 20, 222, 250), "0");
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
